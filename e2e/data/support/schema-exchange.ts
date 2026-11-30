import fs from "fs";
import path from "path";
import { expect, type Page, type Route } from "@playwright/test";
import { openDataGateway } from "./open-data-gateway";

/** Waits for a GET/POST whose path ends with `suffix` (no query string involved). */
export function pathEndsWith(url: string, suffix: string): boolean {
  return new URL(url).pathname.toLowerCase().endsWith(suffix.toLowerCase());
}

/**
 * Captures the export file the console downloads without navigating: the modal anchor-clicks the
 * cross-origin `schema_export_` file URL, which can navigate the page away, so that request is
 * aborted and its URL kept (as data-gateway-flow.spec.ts's export step does), then fetched with
 * `page.request`. Arm it BEFORE clicking Export; `file()` resolves once the URL was seen.
 */
export async function armExportFileCapture(page: Page) {
  let url: string | null = null;
  const handler = (route: Route) => {
    url = route.request().url();
    return route.abort();
  };
  await page.route(/schema_export_/, handler);
  return {
    file: async (timeout = 90_000): Promise<{ url: string; body: Buffer }> => {
      await expect
        .poll(() => url, { timeout, message: "the export file URL (schema-export notification)" })
        .not.toBeNull();
      await page.unroute(/schema_export_/, handler);
      const response = await page.request.get(url as unknown as string);
      expect(response.status(), "export file download").toBe(200);
      return { url: url as unknown as string, body: await response.body() };
    },
    dispose: () => page.unroute(/schema_export_/, handler).catch(() => {}),
  };
}

/**
 * Exports through the page bar's Export button. `scope` "all" keeps step 1's default; a list of
 * names picks "Selected schemas" and ticks them. `schemaOnly` unticks the optional includes.
 * Returns the exported file (written to `outPath`) and the export request body.
 */
export async function exportViaConsole(
  page: Page,
  outPath: string,
  options: { names?: string[]; schemaOnly?: boolean } = {},
): Promise<{ file: Record<string, unknown>; request: Record<string, unknown> }> {
  const capture = await armExportFileCapture(page);
  try {
    await page.getByRole("button", { name: "Export", exact: true }).first().click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByRole("heading", { name: "Schemas", exact: true })).toBeVisible({
      timeout: 30_000,
    });
    if (options.names) {
      await dialog.getByRole("radio", { name: "Selected schemas" }).click();
      const search = dialog.getByPlaceholder("Search schemas");
      for (const name of options.names) {
        await search.fill(name);
        await dialog.getByRole("checkbox", { name, exact: true }).check();
      }
      await search.fill("");
    }
    await dialog.getByRole("button", { name: "Next", exact: true }).click();
    if (options.schemaOnly) {
      const selectAll = dialog.getByRole("checkbox", { name: "Select all" });
      await expect(selectAll).toBeChecked();
      await selectAll.click();
      await expect(selectAll).not.toBeChecked();
    }
    await dialog.getByRole("button", { name: "Select file type" }).click();
    const exportRequest = page.waitForRequest(
      (r) => r.method() === "POST" && pathEndsWith(r.url(), "/schema-exchange/export"),
      { timeout: 30_000 },
    );
    await dialog.getByRole("button", { name: "Export", exact: true }).click();
    const request = (await exportRequest).postDataJSON() as Record<string, unknown>;
    await expect(dialog).toBeHidden({ timeout: 15_000 });
    const { body } = await capture.file();
    // The aborted cross-origin file navigation can leave a blank page: start the next step afresh.
    // Retried: the aborted navigation can interrupt this goto (chrome-error://).
    await expect(async () => openDataGateway(page)).toPass({ timeout: 90_000 });
    fs.mkdirSync(path.dirname(outPath), { recursive: true });
    fs.writeFileSync(outPath, body);
    return { file: JSON.parse(body.toString("utf8")) as Record<string, unknown>, request };
  } finally {
    await capture.dispose();
  }
}
