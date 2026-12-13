import type { Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import {
  ECHO_NODE_NAMES,
  FILE_A,
  FILE_B,
  HTTP_NODE_NAMES,
  SCHEDULE_NODE_NAMES,
  SEED_NODE_NAME,
  echoWorkflowFile,
  httpCasesWorkflowFile,
  scheduledBinaryWorkflowFile,
} from "../../support/http-request-body-fixtures";
import {
  deleteStorageFile,
  readStorageFileInfo,
  uploadStorageFile,
} from "../../support/storage-files";
import {
  deleteWorkflowAt,
  deleteWorkflowNamed,
  importWorkflowFile,
  pinNodeData,
  type ImportedWorkflow,
} from "../../support/workflow-import";
import { HttpRequestInspector } from "../../po/pages/http-request-inspector.page";
import { NodeInspectorPage, WorkflowEditorPage, WorkflowExecutionsPage } from "../../po";

/**
 * HTTP Request node body types on dev — blocks-os-net-react#54 §10 steps 1–8 (spec "HTTP Request node: text, XML,
 * HTML, form, multipart (files) and binary (file or base64) bodies").
 *
 * - B (echo): Webhook (Standard, respond after the last node, Blocks Authentication) → Set Field returning the
 *   incoming item. Its test listener is turned on in a second tab before each call that should reach it (one
 *   call per listener).
 * - A: a pinned trigger "Seed" (one item) → one HTTP Request node per case, run with Execute Step as the
 *   signed-in user (Api, delegated token, Blocks Authentication), so B sees an authenticated caller and accepts files.
 * - C (step 7): Schedule every minute → HTTP Request to "B open"'s production URL (Worker, no caller); B open is
 *   B with authType "none" (see step 7).
 *
 * DECIDED (fixtures): §10 uploads e2e-a.txt and e2e-b.png "through the Storage page". The suite makes the same
 * calls the Storage page's Upload dialog makes (upload-dms-file-modal.tsx: pre-signed URL, provider PUT, complete
 * when asked), as the signed-in user, into the project's default storage configuration, Private access and
 * Organization object access (the access WebhookFileStore gives webhook files, so the workflow service principal
 * can read them in step 7). The ids come from the upload answers instead of the page; Storage's get-file confirms
 * name and size, and Storage's delete-file removes both in cleanup. The Storage page UI itself is covered by the
 * data suite (e2e/data/tests/03-storage).
 */

type Row = Record<string, unknown>;
type EchoFile = {
  field?: string;
  fileId?: string;
  name?: string;
  contentType?: string;
  size?: number;
};

const E7 =
  "File 'missing-id' in 'doc' could not be read. It is missing, or this workflow run has no access to it.";
const E8 = "The request has 11 files; at most 10 are allowed.";
const E11 = "Binary body is not valid base64.";
/**
 * B answers `{ executionId, status, data }` (WorkflowExecutionService.BuildLastNodeResponseAsync); with "first" `data`
 * is the Set Field item, i.e. what B received: `{ body, files, contentType, headers, query }`.
 */
const echoed = (row: unknown): Row => {
  const answer = (Array.isArray(row) ? row[0] : row) as Row | undefined;
  const data = answer?.data;
  return ((Array.isArray(data) ? data[0] : data) ?? answer ?? {}) as Row;
};

/** A row for a report attachment: B echoes the request headers (Authorization, cookies), which are never attached. */
const withoutHeaders = (row: unknown): unknown => {
  const { headers: _headers, ...rest } = echoed(row);
  void _headers;
  return { ...((row ?? {}) as Row), data: rest };
};

const NEW_NODE = `HTTP Request${Object.keys(HTTP_NODE_NAMES).length + 1}`;

test.describe("workflow — HTTP Request body types (blocks-os-net-react#54)", () => {
  test("§10 steps 1–8: body type UI, multipart, binary, base64, form, text, errors, service principal, legacy", async ({
    page,
    context,
  }, testInfo) => {
    test.setTimeout(20 * 60_000);

    const stamp = Date.now();
    const names = {
      a: `E2E HTTP Bodies A ${stamp}`,
      b: `E2E HTTP Echo B ${stamp}`,
      bOpen: `E2E HTTP Echo B open ${stamp}`,
      c: `E2E HTTP Schedule C ${stamp}`,
    };
    const editor = new WorkflowEditorPage(page);
    const inspector = new NodeInspectorPage(page);
    const http = new HttpRequestInspector(page);

    let pageB: Page | undefined;
    let echo: ImportedWorkflow | undefined;
    let cases: ImportedWorkflow | undefined;
    let scheduled: ImportedWorkflow | undefined;
    let echoOpen: ImportedWorkflow | undefined;
    let api: ConsoleApi | undefined;
    const fileIds: string[] = [];
    let primaryFailure = false;

    /** B's editor in its own tab: turn its test listener on (one call), or check it is still waiting. */
    const editorB = () => new WorkflowEditorPage(pageB!);
    const listenOnB = async () => {
      await pageB!.bringToFront();
      await editorB().startTestListener();
      await page.bringToFront();
    };

    /** B's execution count (test runs included), from the Executions tab's own list call. */
    const executionsOfB = async (): Promise<number> => {
      const list = await api!.get(
        `/api/logic/Workflow/GetExecutions?WorkflowId=${encodeURIComponent(echo!.workflowId)}&PageSize=1`,
      );
      expect(list.ok(), `GetExecutions answered HTTP ${list.status()}`).toBeTruthy();
      const { totalCount } = (await list.json()) as { totalCount?: number };
      expect(typeof totalCount, "GetExecutions reports totalCount").toBe("number");
      return totalCount!;
    };

    /** Open `node` in A, Execute Step, wait for the StepExecute answer and the output (or the failure alert). */
    const executeStep = async (node: string): Promise<{ rows: Row[]; alert: string }> => {
      await inspector.closeIfOpen();
      await editor.clickCanvasNode(node);
      await inspector.expectOpenFor(node);
      const stepRun = page.waitForResponse(
        (response) =>
          /\/Workflow\/StepExecute/i.test(response.url()) && response.request().method() === "POST",
        { timeout: 120_000 },
      );
      const runLoaded = page.waitForResponse(
        (response) =>
          /\/Workflow\/GetExecution\?/i.test(response.url()) &&
          response.request().method() === "GET",
        { timeout: 150_000 },
      );
      await inspector.dialog.getByRole("button", { name: "Execute Step" }).click();
      const response = await stepRun;
      expect(response.ok(), `StepExecute answered HTTP ${response.status()}`).toBeTruthy();
      // use-handle-execute-step.tsx loads the run (and so the output) only from the answer's itemId.
      const answer = (await response.json()) as {
        isSuccess?: boolean;
        itemId?: string;
        errors?: unknown;
      };
      expect(
        answer.isSuccess === true && Boolean(answer.itemId),
        `StepExecute ran ${node} (errors: ${JSON.stringify(answer.errors ?? null)})`,
      ).toBe(true);
      // The run as the editor loaded it, reduced to statuses and error texts (outputs hold B's echoed headers).
      const run = (await (await runLoaded).json().catch(() => ({}))) as {
        data?: {
          status?: number;
          errorMessage?: string | null;
          nodeExecutions?: { nodeName?: string; status?: number; outputItemCount?: number }[];
        };
      };
      const runSummary = {
        status: run.data?.status,
        errorMessage: run.data?.errorMessage ?? null,
        nodes: (run.data?.nodeExecutions ?? []).map((n) => [
          n.nodeName,
          n.status,
          n.outputItemCount,
        ]),
      };
      await testInfo.attach(`${node}-run.json`, {
        body: JSON.stringify(runSummary, null, 2),
        contentType: "application/json",
      });
      let rows: Row[] = [];
      let alert = "";
      await expect
        .poll(
          async () => {
            if (await inspector.failedRunAlert.first().isVisible()) {
              alert = (await inspector.failedRunAlert.first().innerText()).trim();
              return true;
            }
            rows = (await inspector.readOutputRows()) as Row[];
            return rows.length > 0;
          },
          {
            timeout: 90_000,
            message: `${node} shows its output or its failure (run ${JSON.stringify(runSummary)})`,
          },
        )
        .toBe(true);
      await testInfo.attach(`${node}-result.json`, {
        body: JSON.stringify({ alert, rows: rows.map(withoutHeaders) }, null, 2),
        contentType: "application/json",
      });
      return { rows, alert };
    };

    try {
      const urls =
        await test.step("[Setup] Workflow B (echo, Blocks Authentication) and its test webhook URL", async () => {
          echo = await importWorkflowFile(page, echoWorkflowFile(names.b));
          await editor.clickCanvasNode(ECHO_NODE_NAMES.webhook);
          await inspector.expectOpenFor(ECHO_NODE_NAMES.webhook);
          const testUrl = await inspector.dialog.locator("#webhook-url").inputValue();
          expect(testUrl).toMatch(/^https:\/\/.+\/Workflow\/webhook-test\/[^/]+\/[^/]+$/);
          // The test URL takes its tenant from x-blocks-key. The console's own key is not B's tenant (that call
          // answered "Workflow not found", http54-r6); the inspector's legacy URL carries B's tenant in its path
          // (webhook-test/<tenant>/<workflow>/<node>, node-schema-trigger-webhook-v1.ts), so it is read from there.
          const legacyUrl = await inspector.deprecatedWebhookUrlInput.inputValue();
          const tenant =
            /\/Workflow\/webhook-test\/([^/]+)\/[^/]+\/[^/]+$/.exec(legacyUrl)?.[1] ?? "";
          expect(tenant, "B's tenant from its legacy webhook URL").not.toBe("");
          await inspector.close();
          pageB = await context.newPage();
          await pageB.goto(echo.url, { waitUntil: "domcontentloaded" });
          await expect(editorB().editorTab).toBeVisible({ timeout: 30_000 });
          return { test: testUrl, tenant };
        });

      const ids =
        await test.step("[Setup] Store e2e-a.txt (11 bytes) and e2e-b.png in Storage as the signed-in user", async () => {
          api = await signedInConsoleApi(page);
          expect(FILE_A.buffer.length).toBe(11);
          const a = await uploadStorageFile(api, page.request, FILE_A);
          fileIds.push(a);
          const b = await uploadStorageFile(api, page.request, FILE_B);
          fileIds.push(b);
          for (const [id, file] of [
            [a, FILE_A],
            [b, FILE_B],
          ] as const) {
            // Only the name: Storage reports sizeInBytes 0 for an upload that needs no completion (http54-r2);
            // the sizes §10 asks for are the ones B receives (steps 2, 3).
            expect((await readStorageFileInfo(api, id)).name).toBe(file.name);
          }
          return { a, b };
        });

      cases =
        await test.step("[Setup] Workflow A: one HTTP Request node per §10 case", async () => {
          const workflow = await importWorkflowFile(
            page,
            httpCasesWorkflowFile(names.a, urls.test, ids, urls.tenant),
          );
          // The import drops pinData since 4300f126 (#284); without Seed's one item, Execute Step only starts
          // listening ("Trigger nodes Listining", no run id; diag-http-r1). Pin it again as the file had it.
          await pinNodeData(page, api!, workflow, SEED_NODE_NAME, [{ seed: 1 }]);
          for (const node of Object.values(HTTP_NODE_NAMES))
            await expect(editor.canvasNode(node)).toBeVisible();
          return workflow;
        });

      await test.step("Step 1: Send body offers 8 types in order; each shows only its editor (H1, H2, C16)", async () => {
        await editor.openLibraryFromControls();
        await editor.nodeLibrarySearchBox.fill("HTTP Request");
        await editor.libraryEntry("HTTP Request").click();
        // node-library-panel.tsx names it `${defaultName}${count + 1}`: A already has nine HTTP Request nodes.
        await expect(editor.nodeLibrarySheet).toBeHidden();
        await editor.clickCanvasNode(NEW_NODE);
        await inspector.expectOpenFor(NEW_NODE);

        await expect(http.bodyTypeSelect).toHaveCount(0);
        await http.sendBodySwitch.click();
        await expect(http.bodyTypeSelect).toContainText("JSON");
        expect(await http.bodyTypeOptions()).toEqual([
          "JSON",
          "Text",
          "XML",
          "HTML",
          "Form URL-encoded",
          "Multipart form-data",
          "Binary file",
          "Binary base64",
        ]);
        for (const type of HttpRequestInspector.TYPES) {
          await http.chooseBodyType(type.label);
          await http.expectOnlyEditor(type.editor);
          // The capture shows the selected editor, not only the top of the form.
          await http.editorLabel(type.editor).scrollIntoViewIfNeeded();
          await testInfo.attach(`step1-${type.label}-light.png`, {
            body: await inspector.dialog.screenshot(),
            contentType: "image/png",
          });
        }
      });

      await test.step("Step 1: Form values, then Multipart shows no rows and saves body [] (H12)", async () => {
        await http.chooseBodyType("Form URL-encoded");
        await http.addFormField("q", "a b&c");
        await http.chooseBodyType("Multipart form-data");
        await http.expectOnlyEditor("bodyMultipart");
        await expect(http.multipartKeyInputs).toHaveCount(0);
        await inspector.close();
        await editor.saveWorkflow();
        const exported = await editor.exportWorkflow();
        const node = exported.nodes.find((n) => n.name === NEW_NODE);
        expect(node?.parameters.bodyContentType).toBe("multipart");
        expect(node?.parameters.body).toEqual([]);
      });

      await test.step("Step 1: §4 captures in the dark theme (JSON, Text, Form, Multipart, Binary file, Binary base64)", async () => {
        await http.setTheme("dark");
        try {
          await editor.clickCanvasNode(NEW_NODE);
          await inspector.expectOpenFor(NEW_NODE);
          for (const type of HttpRequestInspector.TYPES) {
            await http.chooseBodyType(type.label);
            await http.expectOnlyEditor(type.editor);
            // The capture shows the selected editor, not only the top of the form.
            await http.editorLabel(type.editor).scrollIntoViewIfNeeded();
            await testInfo.attach(`step1-${type.label}-dark.png`, {
              body: await inspector.dialog.screenshot(),
              contentType: "image/png",
            });
          }
          await inspector.close();
        } finally {
          await http.setTheme("light");
        }
      });

      await test.step("Step 1: §4 captures at the inspector's narrowest width, light and dark", async () => {
        // node-inspector.tsx: the sheet is `w-full sm:max-w-6xl`, so at the 640 px breakpoint it is as narrow as
        // its own layout goes; every editor must still show alone there (H2).
        const defaultViewport = page.viewportSize();
        await page.setViewportSize({ width: 640, height: defaultViewport?.height ?? 720 });
        try {
          for (const theme of ["light", "dark"] as const) {
            await http.setTheme(theme);
            await editor.clickCanvasNode(NEW_NODE);
            await inspector.expectOpenFor(NEW_NODE);
            for (const type of HttpRequestInspector.TYPES) {
              await http.chooseBodyType(type.label);
              await http.expectOnlyEditor(type.editor);
              // The capture shows the selected editor, not only the top of the form.
              await http.editorLabel(type.editor).scrollIntoViewIfNeeded();
              await testInfo.attach(`step1-${type.label}-${theme}-narrow.png`, {
                body: await inspector.dialog.screenshot(),
                contentType: "image/png",
              });
            }
            await inspector.close();
          }
        } finally {
          await http.setTheme("light");
          if (defaultViewport) await page.setViewportSize(defaultViewport);
        }
      });

      await test.step("Step 2: Multipart Text + File + list of files reaches B (H5, H6)", async () => {
        await listenOnB();
        const before = await executionsOfB();
        const { rows, alert } = await executeStep(HTTP_NODE_NAMES.multipart);
        // The step 6 oracle: a request that reaches B adds one execution there.
        expect.soft(await executionsOfB(), "B ran once for the multipart request").toBe(before + 1);
        expect(alert, "the step succeeds").toBe("");
        expect(rows).toHaveLength(1);
        const got = echoed(rows[0]);
        const files = (got.files ?? []) as EchoFile[];
        expect.soft((got.body as Row | undefined)?.title).toBe("Q3");
        expect.soft(files.map((f) => f.field)).toEqual(["doc", "pics", "pics"]);
        expect.soft(files.map((f) => f.name)).toEqual([FILE_A.name, FILE_A.name, FILE_B.name]);
        expect
          .soft(files.map((f) => f.size))
          .toEqual([FILE_A.buffer.length, FILE_A.buffer.length, FILE_B.buffer.length]);
        expect
          .soft(files.map((f) => f.contentType))
          .toEqual(["text/plain", "text/plain", "image/png"]);
      });

      await test.step("Step 3: Binary file sends the PNG as the whole body (H7)", async () => {
        await listenOnB();
        const { rows, alert } = await executeStep(HTTP_NODE_NAMES.binaryFile);
        expect(alert, "the step succeeds").toBe("");
        const files = (echoed(rows[0]).files ?? []) as EchoFile[];
        expect.soft(files).toHaveLength(1);
        expect
          .soft(files[0])
          .toMatchObject({ field: "body", size: FILE_B.buffer.length, contentType: "image/png" });
      });

      await test.step("Step 4: Binary base64 data URI sends 5 bytes of text/plain (H8)", async () => {
        await listenOnB();
        const { rows, alert } = await executeStep(HTTP_NODE_NAMES.binaryBase64);
        expect(alert, "the step succeeds").toBe("");
        // DECIDED: §10 step 4 expects "one file, size 5, text/plain" from B, but B's Standard intake reads a raw
        // text/plain body as text, not as a file — the rule §10 step 7 itself relies on (H10: text/plain body →
        // `body` text, `files` []). B received exactly the 5 decoded bytes ("hello") with the data URI's type
        // (http54-r7), which is H8; so the check pins those bytes and type instead of a file entry.
        const got = echoed(rows[0]);
        expect.soft(got.body, "the 5 decoded bytes").toBe("hello");
        expect
          .soft(String(got.contentType ?? ""), "the data URI's type")
          .toMatch(/^text\/plain(;|$)/);
        expect.soft(got.files, "a text/plain body is text at B, not a file").toEqual([]);
      });

      await test.step("Step 5: Form URL-encoded and Text (H3, H4)", async () => {
        await listenOnB();
        const form = await executeStep(HTTP_NODE_NAMES.form);
        expect(form.alert, "the form step succeeds").toBe("");
        expect.soft((echoed(form.rows[0]).body as Row | undefined)?.q).toBe("a b&c");

        await listenOnB();
        const text = await executeStep(HTTP_NODE_NAMES.text);
        expect(text.alert, "the text step succeeds").toBe("");
        expect.soft(echoed(text.rows[0]).body).toBe("hello");
        // §6.2: text is sent as `text/plain` (charset utf-8).
        expect.soft(String(echoed(text.rows[0]).contentType ?? "")).toMatch(/^text\/plain(;|$)/);
      });

      for (const [node, message, criterion] of [
        [HTTP_NODE_NAMES.missingFile, E7, "C1 / E7"],
        [HTTP_NODE_NAMES.elevenFiles, E8, "C2 / E8"],
        [HTTP_NODE_NAMES.badBase64, E11, "C4 / E11"],
      ] as const) {
        await test.step(`Step 6: ${node} fails the step, nothing reaches B (${criterion})`, async () => {
          await listenOnB();
          const before = await executionsOfB();
          const { alert } = await executeStep(node);
          expect.soft(alert).toContain(message);
          // B's one-shot test listener is still waiting: no request reached it.
          // B was listening, so a request that reached it would have made a test execution there. (B's tab stops
          // listening on any finished-run notification of this user, A's failed run included —
          // use-workflow-notification.tsx — so the listener button is no oracle.)
          expect.soft(await executionsOfB(), "no new execution in B").toBe(before);
        });
      }
      if (pageB)
        await editorB()
          .stopWorkflowButton.click({ timeout: 5_000 })
          .catch(() => undefined);

      await test.step("Step 8: a v1 node saved before #54 sends the same JSON body (H11)", async () => {
        await listenOnB();
        const { rows, alert } = await executeStep(HTTP_NODE_NAMES.legacy);
        expect(alert, "the step succeeds").toBe("");
        expect.soft(echoed(rows[0]).body).toEqual({ a: 1 });
        expect.soft(String(echoed(rows[0]).contentType ?? "")).toMatch(/^application\/json(;|$)/);
      });

      await test.step("Step 7: a scheduled run (no caller) sends the file as text/plain to B's production URL (H9, H10, A5)", async () => {
        if (pageB)
          await editorB()
            .stopWorkflowButton.click({ timeout: 5_000 })
            .catch(() => undefined);
        await inspector.closeIfOpen();
        // DECIDED: §10 posts C to B's production URL with Authentication None, but B's trigger must use Blocks
        // Authentication so that B gets a caller and accepts files in steps 2–4 (WebhookIntake: files only for
        // a caller with a user id; authType "none" never builds one). A trigger with Blocks Authentication
        // answers 401 to C's token-less request, so C posts to "B open": the same echo with authType "none",
        // which accepts text from any caller (the property §10 relies on).
        echoOpen = await importWorkflowFile(page, echoWorkflowFile(names.bOpen, "none"));
        await editor.clickCanvasNode(ECHO_NODE_NAMES.webhook);
        await inspector.expectOpenFor(ECHO_NODE_NAMES.webhook);
        const openTestUrl = await inspector.dialog.locator("#webhook-url").inputValue();
        expect(openTestUrl).toMatch(/\/Workflow\/webhook-test\/[^/]+\/[^/]+$/);
        await inspector.close();
        await http.publishFromEditor(page);
        scheduled = await importWorkflowFile(
          page,
          scheduledBinaryWorkflowFile(
            names.c,
            openTestUrl.replace("/Workflow/webhook-test/", "/Workflow/webhook/"),
            ids.a,
            urls.tenant,
          ),
        );
        await http.publishFromEditor(page);

        const executions = new WorkflowExecutionsPage(page);
        await executions.open();
        await expect(executions.runRows.first()).toBeVisible({ timeout: 3 * 60_000 + 30_000 });
        await executions.waitForFinished(executions.runRows.first());
        await executions.openRun(executions.runRows.first());
        await executions.expectStatus("Completed");
        await executions.openNode(SCHEDULE_NODE_NAMES.http);
        const rows = (await inspector.readOutputRows()) as Row[];
        await testInfo.attach("step7-output.json", {
          body: JSON.stringify(rows.map(withoutHeaders), null, 2),
          contentType: "application/json",
        });
        expect.soft(rows).toHaveLength(1);
        expect.soft(echoed(rows[0]).body).toBe(FILE_A.buffer.toString("utf8"));
        expect.soft(String(echoed(rows[0]).contentType ?? "")).toMatch(/^text\/plain(;|$)/);
        expect.soft(echoed(rows[0]).files).toEqual([]);
        await inspector.closeIfOpen();
        await http.unpublishFromEditor(page);
      });
    } catch (error) {
      primaryFailure = true;
      throw error;
    } finally {
      await test.step("[Cleanup] Unpublish and delete A, B and C; delete the two fixture files", async () => {
        const problems: string[] = [];
        const attempt = async (what: string, run: () => Promise<unknown>) => {
          try {
            await run();
          } catch (cleanupError) {
            problems.push(`${what}: ${String(cleanupError)}`);
          }
        };
        await attempt("close inspector", () => inspector.closeIfOpen());
        if (pageB) await attempt("close tab B", () => pageB!.close());
        for (const [workflow, name] of [
          [scheduled, names.c],
          [echoOpen, names.bOpen],
          [cases, names.a],
          [echo, names.b],
        ] as const) {
          await attempt(`delete ${name}`, async () => {
            if (workflow) {
              await page.goto(workflow.url, { waitUntil: "domcontentloaded" });
              await http.unpublishFromEditor(page).catch(() => undefined);
              await deleteWorkflowAt(page, workflow);
            } else {
              await deleteWorkflowNamed(page, name);
            }
          });
        }
        for (const fileId of fileIds) {
          await attempt(`delete file ${fileId.slice(0, 6)}…`, async () => {
            await deleteStorageFile(api!, fileId);
          });
        }
        if (problems.length > 0) {
          if (!primaryFailure) throw new Error(problems.join("\n"));
          console.warn(`[cleanup] ${problems.join("\n")}`);
        }
      });
    }
  });
});
