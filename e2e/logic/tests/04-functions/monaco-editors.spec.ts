import type { Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { CODE_NODE_NAMES, twoCodeNodesWorkflowFile } from "../../support/code-node-fixtures";
import {
  createFunctionInUi,
  deleteFunctionInUi,
  openInFreshDocument,
  type CreatedFunction,
} from "../../support/function-ui";
import { readLogicProject } from "../../support/logic-project";
import {
  deleteWorkflowAt,
  deleteWorkflowNamed,
  importWorkflowFile,
  type ImportedWorkflow,
} from "../../support/workflow-import";
import { NodeInspectorPage, TopbarComponent, WorkflowEditorPage } from "../../po";

/**
 * Bundled Monaco: the editors of the functions and workflow areas on the merged console.
 *
 * The old logic console loaded Monaco's AMD build from `/monaco/vs` (blocks-logic#435's safe loader), and this spec held
 * and blocked those `loader.js` requests. The merged console bundles Monaco (`client/app/lib/monaco-bundled.ts`, set up by
 * the logic routes before their first editor), so there is no loader request to hold or abort: those steps (early unmount
 * with a held loader, the loader-request count, the blocked `loader.js`) are not carried; the hook's own behaviour on a
 * failed load and on an early unmount is covered by `monaco-loader.test.ts` (Vitest). What still holds, and is checked here:
 * - the function editor and the workflow Code node editor render and offer `ctx.` / `$` completions;
 * - leaving Code for Runs and back never loads Monaco again from `/monaco/vs` or a CDN, and records no cancelation rejection;
 * - dark and back gives the same editor themes.
 * Fixtures: one function created for the test through "New function" (never run or deployed) and a workflow with
 * two Code nodes; both are deleted at the end.
 */

/** Where the old console's AMD Monaco, and the library's CDN default, were served from: nothing may request either. */
const FORBIDDEN_MONACO_SOURCE = /\/monaco\/vs\/|cdn\.jsdelivr\.net/;

type Watch = { rejections: string[]; pageErrors: string[]; consoleErrors: string[] };

/** Records unhandled rejections (reason type/message), page errors and console errors from now on. */
async function watchPage(page: Page): Promise<Watch> {
  const watch: Watch = { rejections: [], pageErrors: [], consoleErrors: [] };
  await page
    .exposeFunction("__e2eRejection", (text: string) => watch.rejections.push(text))
    .catch(() => undefined);
  await page.addInitScript(() => {
    window.addEventListener("unhandledrejection", (event) => {
      const reason = event.reason as
        { type?: unknown; msg?: unknown; message?: unknown } | undefined;
      const raw: unknown = event.reason;
      const target = raw instanceof Event ? raw.target : null;
      const text = JSON.stringify({
        type: reason?.type,
        msg: reason?.msg,
        message: reason?.message ?? String(reason),
        // A bare DOM Event (not an Error), and the tag of the element it was fired on.
        event: raw instanceof Event && !(raw instanceof ErrorEvent),
        target: target instanceof Element ? target.tagName : undefined,
      });
      (window as unknown as { __e2eRejection?: (t: string) => void }).__e2eRejection?.(text);
    });
  });
  page.on("pageerror", (error) => watch.pageErrors.push(error.message));
  page.on("console", (message) => {
    if (message.type() === "error") watch.consoleErrors.push(message.text());
  });
  return watch;
}

const reset = (watch: Watch) => {
  watch.rejections.length = 0;
  watch.pageErrors.length = 0;
  watch.consoleErrors.length = 0;
};

const cancelations = (watch: Watch) =>
  [...watch.rejections, ...watch.pageErrors].filter((text) => /cancel/i.test(text));

test.describe("functions and workflow: bundled Monaco editors", () => {
  test("editors render with completions, never reload Monaco, follow the theme", async ({
    page,
  }, testInfo) => {
    test.setTimeout(12 * 60_000);

    const project = readLogicProject();
    expect(project, "suite setup saved the shared project").toBeTruthy();
    const watch = await watchPage(page);
    const forbiddenRequests: string[] = [];
    page.on("request", (request) => {
      if (FORBIDDEN_MONACO_SOURCE.test(request.url())) forbiddenRequests.push(request.url());
    });
    const editor = new WorkflowEditorPage(page);
    const inspector = new NodeInspectorPage(page);
    const topbar = new TopbarComponent(page);
    const stamp = Date.now();
    const workflowName = `E2E Monaco ${stamp}`;
    let fn: CreatedFunction | undefined;
    let workflow: ImportedWorkflow | undefined;
    let primaryFailure = false;

    const codeTab = page.getByRole("tab", { name: /^Code/ }).first();
    const runsTab = page.getByRole("tab", { name: /^Runs/ }).first();
    const codePanel = page
      .getByRole("tabpanel")
      .filter({ has: page.locator(".monaco-editor") })
      .first();

    try {
      await test.step("[Setup] Create a function to open", async () => {
        fn = await createFunctionInUi(page, `e2e-monaco-${stamp}`);
      });

      await test.step("Step 2: on Code the editor renders, with ctx. completions", async () => {
        await codeTab.click();
        await expect(codeTab).toHaveAttribute("data-state", "active");
        // One Monaco editor shows the selected file (index.js or package.json); "both editors" in the
        // spec are this function editor and the workflow Code node field (step 3).
        await expect(codePanel.locator(".monaco-editor")).toHaveCount(1, { timeout: 60_000 });
        await page.getByRole("button", { name: "package.json", exact: true }).click();
        await expect(codePanel.locator(".monaco-editor")).toHaveCount(1);
        await page.getByRole("button", { name: "index.js", exact: true }).click();
        await expect(codePanel.locator(".monaco-editor")).toHaveCount(1);
        const source = codePanel.locator(".monaco-editor").first();
        await source.locator(".view-lines").click();
        await page.keyboard.press("Control+End");
        await page.keyboard.press("Enter");
        await page.keyboard.type("ctx.");
        const suggestions = source.locator(".suggest-widget .monaco-list-row");
        await expect(suggestions.first(), "ctx. completions").toBeVisible({ timeout: 15_000 });
        await page.keyboard.press("Escape");
        for (let i = 0; i < 3; i++) await page.keyboard.press("Control+Z");
        expect(cancelations(watch)).toEqual([]);
      });

      await test.step("Step 4: Code → Runs → Code three times does not reload Monaco", async () => {
        for (let i = 0; i < 3; i++) {
          await runsTab.click();
          await expect(runsTab).toHaveAttribute("data-state", "active");
          await codeTab.click();
          await expect(codePanel.locator(".monaco-editor")).toHaveCount(1);
        }
        await page.waitForTimeout(2_000);
        expect(cancelations(watch), "no cancelation rejection").toEqual([]);
      });

      await test.step("Step 6: dark and back gives the same editor themes", async () => {
        const themeOf = async () =>
          (await codePanel.locator(".monaco-editor").first().getAttribute("class"))
            ?.split(/\s+/)
            .filter((c) => /^(?:vs.*|.*(?:dark|light|theme).*)$/i.test(c))
            .sort()
            .join(" ") ?? "";
        const before = await themeOf();
        await topbar.switchToDark();
        await topbar.expectThemeApplied("dark");
        await expect
          .poll(themeOf, { message: "the editors switch to a dark theme" })
          .not.toBe(before);
        await topbar.switchToLight();
        await topbar.expectThemeApplied("light");
        await expect.poll(themeOf, { message: "the editors return to their theme" }).toBe(before);
      });

      await test.step("Step 3: Code node A → B → A, then $ completions", async () => {
        workflow = await importWorkflowFile(page, twoCodeNodesWorkflowFile(workflowName));
        // A full load, so the Monaco instance is not loaded yet in this document.
        await openInFreshDocument(page, workflow.url);
        await expect(editor.canvasNode(CODE_NODE_NAMES.codeA)).toBeVisible({ timeout: 60_000 });
        reset(watch);
        await editor.clickCanvasNode(CODE_NODE_NAMES.codeA);
        await inspector.expectOpenFor(CODE_NODE_NAMES.codeA);
        await inspector.close();
        await editor.clickCanvasNode(CODE_NODE_NAMES.codeB);
        await inspector.expectOpenFor(CODE_NODE_NAMES.codeB);
        await inspector.close();
        await editor.clickCanvasNode(CODE_NODE_NAMES.codeA);
        await inspector.expectOpenFor(CODE_NODE_NAMES.codeA);
        const codeEditor = inspector.dialog.locator(".monaco-editor").first();
        await expect(codeEditor, "Code A's editor shows").toBeVisible({ timeout: 60_000 });
        expect(cancelations(watch), "no cancelation rejection").toEqual([]);

        await codeEditor.locator(".view-lines").click();
        await page.keyboard.press("Control+End");
        await page.keyboard.press("Enter");
        await page.keyboard.type("$");
        const suggestions = codeEditor.locator(".suggest-widget .monaco-list-row");
        await expect(
          suggestions.filter({ hasText: "$json" }).first(),
          "$json completion",
        ).toBeVisible({ timeout: 15_000 });
        await expect(
          suggestions.filter({ hasText: "$items" }).first(),
          "$items completion",
        ).toBeVisible();
        // Escape closes the suggestions (and may close the inspector sheet too).
        await page.keyboard.press("Escape");
        await inspector.closeIfOpen();
      });

      await test.step("Step 5: no request went to /monaco/vs or a CDN during the whole run", async () => {
        await testInfo.attach("monaco-sources.json", {
          body: JSON.stringify(forbiddenRequests, null, 2),
          contentType: "application/json",
        });
        expect(forbiddenRequests, "Monaco is bundled: nothing is fetched from /monaco/vs or a CDN").toEqual([]);
      });
    } catch (error) {
      primaryFailure = true;
      throw error;
    } finally {
      await test.step("[Cleanup] Delete the fixtures this spec created", async () => {
        // Cleanup (§10): nothing else changed; remove the fixtures.
        const failures: string[] = [];
        await page.unrouteAll({ behavior: "ignoreErrors" }).catch(() => undefined);
        try {
          if (workflow) await deleteWorkflowAt(page, workflow);
          else await deleteWorkflowNamed(page, workflowName).catch(() => undefined);
        } catch (cleanupError) {
          failures.push(`workflow: ${String(cleanupError)}`);
        }
        try {
          if (fn) await deleteFunctionInUi(page, fn);
        } catch (cleanupError) {
          failures.push(`function: ${String(cleanupError)}`);
        }
        if (failures.length && !primaryFailure)
          throw new Error(`cleanup failed: ${failures.join("; ")}`);
        if (failures.length) console.warn(`[cleanup] ${failures.join("; ")}`);
      });
    }
  });
});
