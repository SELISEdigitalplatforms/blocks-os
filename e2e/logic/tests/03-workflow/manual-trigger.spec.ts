import type { Page, Request, Response } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import {
  HOOK_NODE_NAMES,
  MANUAL_NODE_NAMES,
  STAMP_VALUE,
  hookWorkflowFile,
  manualWorkflowFile,
} from "../../support/manual-trigger-fixtures";
import {
  deleteWorkflowAt,
  deleteWorkflowNamed,
  importWorkflowFile,
  type ImportedWorkflow,
} from "../../support/workflow-import";
import { HttpRequestInspector } from "../../po/pages/http-request-inspector.page";
import { NodeInspectorPage, WorkflowEditorPage, WorkflowExecutionsPage } from "../../po";

/**
 * Manual Trigger on dev — blocks-os-net-react#165 §10 steps 1–9 (Phase 2 of story #161; Phase 1 #164 is the
 * server). Also the #145 repro (step 5): a run of another workflow must leave a listening tab alone.
 *
 * - A: Manual Trigger "Start" → Set Field "Stamp" (support/manual-trigger-fixtures.ts).
 * - B: Webhook "Hook" (Authentication None, answers "Queued") → Set Field "Echo", listened to in a second tab.
 *
 * No interception: every answer comes from dev. The 2-minute safety net, the notification/response race, start
 * failures, unmount, malformed payloads, long text and the list/version-history dialogs are unit-tested (§10).
 */

const NOTICE =
  "Starts a test run when you click Execute Workflow, or Execute step on a node after it. Publishing does nothing to this trigger: a published workflow never starts from it. Output: one empty item.";
const PALETTE_DESCRIPTION = "Starts a test run when you click Execute Workflow";
const WARNING_SOME =
  "Manual Triggers never start the published workflow. Only its other triggers do.";
const WARNING_ALL =
  "This workflow has only Manual Triggers, so it cannot be published. Add another trigger to publish it.";
const LISTENER_REFUSAL =
  "A Manual Trigger does not listen for test events. Use Execute Workflow to run it.";

type Row = Record<string, unknown>;

const isPost = (request: Request, path: RegExp) =>
  request.method() === "POST" && path.test(new URL(request.url()).pathname);
const isGetExecution = (request: Request, executionId: string) =>
  request.method() === "GET" &&
  /\/Workflow\/GetExecution$/.test(new URL(request.url()).pathname) &&
  new URL(request.url()).searchParams.get("ExecutionId") === executionId;
const disablesListener = (request: Request) =>
  isPost(request, /\/Workflow\/TriggerListener$/) &&
  /"EnableListener"\s*:\s*false/i.test(request.postData() ?? "");

/** Every request a page sends from now on, until `stop()`. */
const recordRequests = (target: Page) => {
  const requests: Request[] = [];
  const onRequest = (request: Request) => requests.push(request);
  target.on("request", onRequest);
  return { requests, stop: () => target.off("request", onRequest) };
};

test.describe("workflow — Manual Trigger (blocks-os-net-react#165)", () => {
  test("§10 steps 1–9: import, palette, manual run, Execute step, #145, publish warnings, refusals", async ({
    page,
    context,
  }, testInfo) => {
    test.setTimeout(15 * 60_000);
    await page.setViewportSize({ width: 1440, height: 900 });

    const stamp = Date.now();
    const names = { a: `e2e-manual-161-a-${stamp}`, b: `e2e-manual-161-b-${stamp}` };
    const editor = new WorkflowEditorPage(page);
    const inspector = new NodeInspectorPage(page);
    const executions = new WorkflowExecutionsPage(page);
    const publishing = new HttpRequestInspector(page);

    let api: ConsoleApi | undefined;
    let workflowA: ImportedWorkflow | undefined;
    let workflowB: ImportedWorkflow | undefined;
    let pageB: Page | undefined;
    let primaryFailure = false;

    const screenshot = async (name: string, target: Page = page) =>
      testInfo.attach(name, { body: await target.screenshot(), contentType: "image/png" });

    /** A's execution count (test runs included), from the Executions tab's own list call. */
    const executionsOfA = async (): Promise<number> => {
      const list = await api!.get(
        `/api/logic/Workflow/GetExecutions?WorkflowId=${encodeURIComponent(workflowA!.workflowId)}&PageSize=1`,
      );
      expect(list.ok(), `GetExecutions answered HTTP ${list.status()}`).toBeTruthy();
      const { totalCount } = (await list.json()) as { totalCount?: number };
      expect(typeof totalCount, "GetExecutions reports totalCount").toBe("number");
      return totalCount!;
    };

    const openInEditor = async (name: string) => {
      await inspector.closeIfOpen();
      await editor.clickCanvasNode(name);
      await inspector.expectOpenFor(name);
    };

    /** The publish dialog the editor opens from its header (first-publish confirm or version dialog). */
    const openPublishDialog = async (target: Page = page) => {
      const main = target.getByRole("button", { name: /^(Publish|Published)$/ }).first();
      await expect(main).toBeEnabled({ timeout: 30_000 });
      await main.click();
      const dialog = target.getByRole("dialog").last();
      await expect(dialog).toBeVisible();
      return dialog;
    };

    try {
      await test.step("[Setup] Signed-in console API (fixture calls only)", async () => {
        api = await signedInConsoleApi(page);
      });

      await test.step("Step 1: import keeps the Manual Trigger and stores {} (Phase 1 rule 3a)", async () => {
        const loaded = page.waitForResponse(
          (response: Response) =>
            response.request().method() === "GET" &&
            /\/Workflow\/Get$/.test(new URL(response.url()).pathname),
          { timeout: 120_000 },
        );
        workflowA = await importWorkflowFile(page, manualWorkflowFile(names.a));
        const body = (await (await loaded).json()) as {
          data?: {
            nodes?: { name?: string; type?: string; parameters?: unknown; pinData?: unknown }[];
          };
        };
        const start = body.data?.nodes?.find((node) => node.name === MANUAL_NODE_NAMES.start);
        expect(start?.type, "Start is still a Manual Trigger").toBe("manual");
        expect(start?.parameters, "Start's parameters are stored as {}").toEqual({});
        expect(start?.pinData ?? null, "Start has no pinData").toBeNull();
      });

      await test.step("Step 2: palette entry, naming, inspector notice and guide (H1, H2, H3, C11)", async () => {
        await editor.openLibraryFromControls();
        await editor.nodeLibrarySearchBox.fill("Manual");
        const entry = editor.libraryEntry("Manual Trigger");
        await expect(entry).toBeVisible();
        await expect(entry).toContainText(PALETTE_DESCRIPTION);
        // H1: enabled however many Manual Triggers the workflow already has (A has one).
        expect(
          await entry.getAttribute("aria-disabled"),
          "Manual Trigger is not disabled",
        ).toBeNull();
        await entry.click();
        // H2: <defaultName><count+1>, so the second Manual Trigger is "Manual Trigger2".
        await expect(editor.canvasNode(MANUAL_NODE_NAMES.added)).toBeVisible();

        await openInEditor(MANUAL_NODE_NAMES.added);
        // H3: the verbatim notice in a display field.
        await expect(inspector.dialog.getByText(NOTICE)).toBeVisible();
        await screenshot("step2-inspector-notice-1440x900.png");
        await inspector.guideButton.click();
        await expect(inspector.guidePanelHeading).toBeVisible();
        await expect(
          inspector.dialog.getByRole("heading", { level: 4, name: "Manual Trigger", exact: true }),
        ).toBeVisible();
        await inspector.hideGuideButton.click();
        await inspector.close();
      });

      await test.step("Step 3: a manual run from the trigger menu (H4, H5, H6, H7, §5 items 1–2)", async () => {
        // H7: with two triggers, Play opens a menu listing both by name.
        await expect(editor.executeWorkflowButton).toBeEnabled({ timeout: 30_000 });
        await editor.executeWorkflowButton.click();
        for (const name of [MANUAL_NODE_NAMES.start, MANUAL_NODE_NAMES.added])
          await expect(page.getByRole("menuitem", { name, exact: true })).toBeVisible();
        await page.keyboard.press("Escape");
        await expect(page.getByRole("menuitem")).toHaveCount(0);

        const recording = recordRequests(page);
        // H5: the busy control ("Running workflow", aria-busy) replaces Play from the click (save + start in
        // flight) until the run's finished notification, so it is watched for from before the click.
        // One locator for all of H5 at once: aria-busy, the name "Running workflow" and disabled.
        // A fast run shows the control for only a few hundred ms, shorter than a locator poll interval, so
        // the page itself records the first busy control (label and disabled) the moment it is rendered.
        const runningShown = page.evaluate(
          () =>
            new Promise<{ label: string | null; disabled: boolean }>((resolve, reject) => {
              const find = () =>
                document.querySelector<HTMLButtonElement>(
                  '[role="tabpanel"] .react-flow__controls button[aria-busy="true"]',
                );
              const report = (button: HTMLButtonElement) =>
                resolve({ label: button.getAttribute("aria-label"), disabled: button.disabled });
              const observer = new MutationObserver(() => {
                const button = find();
                if (!button) return;
                observer.disconnect();
                report(button);
              });
              observer.observe(document.body, { subtree: true, childList: true, attributes: true });
              setTimeout(() => {
                observer.disconnect();
                reject(new Error("no busy Execute Workflow control within 60 s"));
              }, 60_000);
            }),
        );
        const itemId = await editor.startManualRun(MANUAL_NODE_NAMES.start);
        expect(await runningShown, "busy control: Running workflow, disabled").toEqual({
          label: "Running workflow",
          disabled: true,
        });
        // The screenshot only when the (fast) run has not finished yet.
        if (await editor.runningControl.isVisible())
          await screenshot("step3-running-control-1440x900.png");
        // H6: Play is enabled again within 60 s, after exactly one GetExecution for this run.
        await expect(editor.executeWorkflowButton).toBeEnabled({ timeout: 60_000 });
        await expect
          .poll(() => recording.requests.filter((r) => isGetExecution(r, itemId)).length, {
            timeout: 15_000,
          })
          .toBe(1);
        recording.stop();
        // H4, §5 item 1: one Update, then one ManualRun, and no TriggerListener at all.
        const updates = recording.requests.filter(
          (r) => r.method() === "PUT" && /\/Workflow\/Update$/.test(new URL(r.url()).pathname),
        );
        const runs = recording.requests.filter((r) => isPost(r, /\/Workflow\/ManualRun$/));
        expect(updates).toHaveLength(1);
        expect(runs).toHaveLength(1);
        expect(recording.requests.indexOf(updates[0])).toBeLessThan(
          recording.requests.indexOf(runs[0]),
        );
        expect(JSON.parse(runs[0].postData() ?? "{}")).toEqual({
          WorkflowId: workflowA!.workflowId,
          NodeId: await editor.nodeId(MANUAL_NODE_NAMES.start),
        });
        expect(
          recording.requests.filter((r) => isPost(r, /\/Workflow\/TriggerListener$/)),
        ).toHaveLength(0);

        // H6: the run is loaded into the canvas.
        await expect(
          editor.canvasNode(MANUAL_NODE_NAMES.stamp).locator(".border-success"),
        ).toBeVisible({
          timeout: 30_000,
        });
        await openInEditor(MANUAL_NODE_NAMES.stamp);
        const stampRows = (await inspector.readOutputRows()) as Row[];
        expect(JSON.stringify(stampRows)).toContain(STAMP_VALUE);
        await openInEditor(MANUAL_NODE_NAMES.start);
        expect(await inspector.readOutputRows(), "Start outputs one empty item").toEqual([{}]);
        await inspector.close();

        await executions.open();
        await executions.waitForRunCount(1);
        await editor.editorTab.click();
        await expect(editor.editorTab).toHaveAttribute("data-state", "active");
      });

      await test.step("Step 4: Execute step below the Manual Trigger never listens (H8, C8 inverse)", async () => {
        const recording = recordRequests(page);
        await openInEditor(MANUAL_NODE_NAMES.stamp);
        const stepRun = page.waitForResponse(
          (response) =>
            /\/Workflow\/StepExecute$/.test(new URL(response.url()).pathname) &&
            response.request().method() === "POST",
          { timeout: 120_000 },
        );
        const runLoaded = page.waitForResponse(
          (response) =>
            /\/Workflow\/GetExecution$/.test(new URL(response.url()).pathname) &&
            response.request().method() === "GET",
          { timeout: 150_000 },
        );
        await inspector.dialog.getByRole("button", { name: "Execute Step" }).click();
        const response = await stepRun;
        expect(response.ok(), `StepExecute answered HTTP ${response.status()}`).toBeTruthy();
        const answer = (await response.json()) as { itemId?: string; code?: string };
        expect(answer.itemId, "StepExecute started a run").toBeTruthy();
        expect(answer.code, "no listener code 101 below a Manual Trigger").not.toBe("101");
        // use-handle-execute-step.tsx loads the step's own run (the answer's itemId), not step 3's run.
        const loaded = await runLoaded;
        expect(loaded.ok(), "the step's run loaded").toBeTruthy();
        expect(new URL(loaded.url()).searchParams.get("ExecutionId"), "the step's own run").toBe(
          answer.itemId,
        );
        await expect
          .poll(async () => JSON.stringify(await inspector.readOutputRows()), { timeout: 60_000 })
          .toContain(STAMP_VALUE);
        recording.stop();
        expect(
          recording.requests.filter((r) => isPost(r, /\/Workflow\/TriggerListener$/)),
        ).toHaveLength(0);
        await expect(editor.stopWorkflowButton).toBeHidden();
        await inspector.close();
      });

      const tenantPath =
        await test.step("Step 5: a run of A leaves B's listening tab alone (#145: H12, H13, C1)", async () => {
          workflowB = await importWorkflowFile(page, hookWorkflowFile(names.b));
          await openInEditor(HOOK_NODE_NAMES.hook);
          // The legacy test URL carries B's tenant in its path: <api>/Workflow/webhook-test/<tenant>/<workflow>/<node>.
          const testUrl = await inspector.deprecatedWebhookUrlInput.inputValue();
          const match = /^(.+\/Workflow)\/webhook-test\/([^/]+)\/[^/]+\/[^/]+$/.exec(testUrl);
          expect(match, "B's test webhook URL with tenant, workflow and node").not.toBeNull();
          await inspector.close();

          pageB = await context.newPage();
          await pageB.setViewportSize({ width: 1440, height: 900 });
          await pageB.goto(workflowB.url, { waitUntil: "domcontentloaded" });
          const editorB = new WorkflowEditorPage(pageB);
          await expect(editorB.editorTab).toBeVisible({ timeout: 30_000 });

          await page.goto(workflowA!.url, { waitUntil: "domcontentloaded" });
          await expect(editor.canvasNode(MANUAL_NODE_NAMES.start)).toBeVisible({ timeout: 30_000 });
          // B's listener goes on only now: its own 2-minute safety net (use-workflow.ts) must not end it
          // during the observation below.
          await editorB.startTestListener();
          const listeningSince = Date.now();
          const recordingB = recordRequests(pageB);
          const runOfA = await editor.startManualRun(MANUAL_NODE_NAMES.start);
          await expect(editor.executeWorkflowButton).toBeEnabled({ timeout: 60_000 });

          // Observe tab 2 for 10 s after A's run finished: B keeps listening and loads nothing of A.
          await pageB.waitForTimeout(10_000);
          await expect(editorB.stopWorkflowButton).toBeVisible();
          expect(
            Date.now() - listeningSince,
            "observed inside B's 2-minute listener window",
          ).toBeLessThan(100_000);
          recordingB.stop();
          expect(
            recordingB.requests.filter(disablesListener),
            "no listener-disable in tab 2",
          ).toHaveLength(0);
          expect(
            recordingB.requests.filter((r) => isGetExecution(r, runOfA)),
            "tab 2 loads nothing of A's run",
          ).toHaveLength(0);

          // H13: B's own test run still stops B's listener and loads into tab 2.
          const response = await page.request.post(testUrl, { data: { probe: "manual-161" } });
          expect(response.status(), `webhook-test answered HTTP ${response.status()}`).toBe(200);
          const body = (await response.json()) as { executionId?: string | null; status?: string };
          expect(body.executionId, `webhook-test did not start a run: ${body.status}`).toBeTruthy();
          expect(body.status).toBe("Queued");
          await expect(editorB.stopWorkflowButton).toBeHidden({ timeout: 30_000 });
          await expect(
            editorB.canvasNode(HOOK_NODE_NAMES.echo).locator(".border-success"),
          ).toBeVisible({ timeout: 30_000 });
          return { prefix: match![1], tenant: match![2] };
        });

      await test.step("Step 6: publish warnings in the editor (C10, H10, H11)", async () => {
        // B (webhook only): no warning in whichever dialog opens.
        await pageB!.bringToFront();
        const dialogB = await openPublishDialog(pageB!);
        await expect(dialogB.getByRole("alert")).toHaveCount(0);
        await dialogB.getByRole("button", { name: "Cancel", exact: true }).click();
        await expect(dialogB).toBeHidden();

        // A (two Manual Triggers only): the version dialog refuses to publish it.
        await page.bringToFront();
        const dialogA = await openPublishDialog();
        await expect(dialogA.getByRole("textbox").first()).toBeVisible();
        await expect(dialogA.getByRole("alert")).toHaveText(WARNING_ALL);
        await screenshot("step6-version-dialog-all-manual-1440x900.png");
        await page.setViewportSize({ width: 390, height: 844 });
        await screenshot("step6-version-dialog-all-manual-390x844.png");
        await page.setViewportSize({ width: 1440, height: 900 });
        // Only Manual Triggers: Publish stays disabled and the workflow stays unpublished.
        await expect(dialogA.getByRole("button", { name: "Publish", exact: true })).toBeDisabled();
        await dialogA.getByRole("button", { name: "Cancel", exact: true }).click();
        await expect(dialogA).toBeHidden();
        await expect(editor.statusBadge).toHaveText("Publish");
      });

      await test.step("Step 7: the production webhook URL refuses a Manual Trigger node id (Phase 1 C6)", async () => {
        const before = await executionsOfA();
        const startId = await editor.nodeId(MANUAL_NODE_NAMES.start);
        const productionUrl = `${tenantPath.prefix}/webhook/${tenantPath.tenant}/${workflowA!.workflowId}/${startId}`;
        const response = await page.request.post(productionUrl, { data: { probe: "manual-161" } });
        // Intended change a32ce1fe (dev, 2026-12-03): A has only Manual Triggers, so step 6 can no longer publish
        // it and the production URL refuses it at the earlier "not published" check
        // (WorkflowExecutionService.TriggerWebhookAsync), before da617ce3's node-type check ("Workflow not
        // found" for a non-webhook node id) is reached. Either way no run starts (checked below).
        expect(response.status(), "production webhook on a Manual Trigger").toBe(200);
        expect(await response.json()).toMatchObject({
          executionId: null,
          status: "Workflow is not published",
        });
        await page.waitForTimeout(5_000);
        expect(await executionsOfA(), "no execution started").toBe(before);
      });

      await test.step("Step 8: TriggerListener refuses a Manual Trigger (C16)", async () => {
        const response = await api!.post("/api/logic/Workflow/TriggerListener", {
          workflowId: workflowA!.workflowId,
          triggerId: await editor.nodeId(MANUAL_NODE_NAMES.start),
          enableListener: true,
        });
        expect(response.ok(), `TriggerListener answered HTTP ${response.status()}`).toBeTruthy();
        const answer = (await response.json()) as { isSuccess?: boolean; errors?: unknown };
        expect(answer.isSuccess).toBe(false);
        expect(JSON.stringify(answer.errors ?? null)).toContain(LISTENER_REFUSAL);
      });

      await test.step("Step 9: the first-publish confirm and the version dialog warn (H9, H10)", async () => {
        await expect(editor.statusBadge).toHaveText("Publish", { timeout: 30_000 });
        // A was never published (only Manual Triggers), so whichever publish dialog opens refuses it.
        const confirm = await openPublishDialog();
        await expect(confirm.getByRole("alert")).toHaveText(WARNING_ALL);
        await expect(confirm.getByRole("button", { name: "Publish", exact: true })).toBeDisabled();
        await screenshot("step9-first-publish-confirm-1440x900.png");
        await confirm.getByRole("button", { name: "Cancel", exact: true }).click();
        await expect(confirm).toBeHidden();

        await editor.openLibraryFromControls();
        await editor.nodeLibrarySearchBox.fill("Webhook");
        await editor.libraryEntry("Webhook").click();
        await expect(editor.canvasNode("Webhook")).toBeVisible();
        await inspector.closeIfOpen();
        await editor.fitViewButton().click();
        // Fit view animates the viewport: drag only once the handles stopped moving, or the drop misses Stamp.
        const handleBox = async () =>
          JSON.stringify(
            await editor
              .targetHandles(editor.canvasNode(MANUAL_NODE_NAMES.stamp))
              .first()
              .boundingBox(),
          );
        let lastBox = await handleBox();
        await expect
          .poll(
            async () => {
              const box = await handleBox();
              const stable = box === lastBox;
              lastBox = box;
              return stable;
            },
            { intervals: [250] },
          )
          .toBe(true);
        await editor.connectNodes("Webhook", MANUAL_NODE_NAMES.stamp);
        await expect(
          editor.edgeBetween(
            await editor.nodeId("Webhook"),
            await editor.nodeId(MANUAL_NODE_NAMES.stamp),
          ),
        ).toHaveCount(1);
        await editor.saveWorkflow();
        const versionDialog = await openPublishDialog();
        await expect(versionDialog.getByRole("alert")).toHaveText(WARNING_SOME);
        // Phase 1 C6 on a published workflow (moved here from step 7 by a32ce1fe: A needs another trigger to
        // be published). With the Webhook added, A publishes; its production URL still refuses the Manual
        // Trigger's node id (da617ce3: the unknown-id answer, before auth or the body) and starts no run.
        await versionDialog.getByRole("button", { name: "Publish", exact: true }).click();
        await expect(editor.statusBadge).toHaveText("Published", { timeout: 30_000 });
        const before = await executionsOfA();
        const startId = await editor.nodeId(MANUAL_NODE_NAMES.start);
        const productionUrl = `${tenantPath.prefix}/webhook/${tenantPath.tenant}/${workflowA!.workflowId}/${startId}`;
        const response = await page.request.post(productionUrl, { data: { probe: "manual-161" } });
        expect(response.status(), "production webhook on a published Manual Trigger").toBe(200);
        expect(await response.json()).toMatchObject({
          executionId: null,
          status: "Workflow not found",
        });
        await page.waitForTimeout(5_000);
        expect(await executionsOfA(), "no execution started").toBe(before);
      });
    } catch (error) {
      primaryFailure = true;
      throw error;
    } finally {
      await test.step("[Cleanup] Close tab 2, unpublish and delete A and B", async () => {
        const problems: string[] = [];
        const attempt = async (what: string, run: () => Promise<unknown>) => {
          try {
            await run();
          } catch (cleanupError) {
            problems.push(`${what}: ${String(cleanupError)}`);
          }
        };
        await attempt("close inspector", () => inspector.closeIfOpen());
        if (pageB) await attempt("close tab 2", () => pageB!.close());
        for (const [workflow, name] of [
          [workflowA, names.a],
          [workflowB, names.b],
        ] as const) {
          await attempt(`delete ${name}`, async () => {
            if (workflow) {
              await page.goto(workflow.url, { waitUntil: "domcontentloaded" });
              await publishing.unpublishFromEditor(page).catch(() => undefined);
              await deleteWorkflowAt(page, workflow);
            } else {
              await deleteWorkflowNamed(page, name);
            }
          });
        }
        if (problems.length > 0 && !primaryFailure) {
          throw new Error(`Cleanup failed:\n${problems.join("\n")}`);
        }
      });
    }
  });
});
