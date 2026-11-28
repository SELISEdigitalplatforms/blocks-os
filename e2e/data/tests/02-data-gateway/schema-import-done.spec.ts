import path from "path";
import { expect, type Page, type Request, type WebSocketRoute } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway, selectSchema } from "../../support/open-data-gateway";
import { legacySchemaDocument, writeLegacySchemaFile } from "../../support/schema-helpers";

/**
 * #114 (Done step: console built-in schema-import notifications, genesis-os ^4.5.3; the bump landed
 * on dev with PR #124, which superseded #114's own PR) §10 Test A (AC1, AC2) and Test B (AC4).
 * The dg_done_* schemas live in the suite's shared project (suite teardown, as #100 E2E-1).
 */

const ts = Date.now();

type ImportEvent = { at: number; correlationId: unknown };

/** Registers the window "schema-import" listener before any navigation (§10 Test A step 1). */
async function recordWindowEvents(page: Page) {
  await page.addInitScript(() => {
    const w = window as unknown as {
      __e2eSchemaImport: Array<{ at: number; correlationId: unknown }>;
    };
    w.__e2eSchemaImport = [];
    window.addEventListener("schema-import", (event) => {
      const detail = (event as CustomEvent).detail as {
        message?: { denormalizedPayload?: unknown };
      };
      let payload = detail?.message?.denormalizedPayload;
      try {
        if (typeof payload === "string") payload = JSON.parse(payload);
      } catch {
        payload = null;
      }
      w.__e2eSchemaImport.push({
        at: Date.now(),
        correlationId: (payload as { CorrelationId?: unknown } | null)?.CorrelationId,
      });
    });
  });
}

function windowEvents(page: Page): Promise<ImportEvent[]> {
  return page.evaluate(
    () => (window as unknown as { __e2eSchemaImport?: ImportEvent[] }).__e2eSchemaImport ?? [],
  );
}

const isExchange = (r: Request) => {
  const p = new URL(r.url()).pathname.toLowerCase();
  return p.endsWith("/schema-exchange/import") || p.endsWith("/schema-exchange/import/preview");
};

/**
 * §10 Test A steps 3.1-3.6: writes the §6 legacy fixture, chooses it, reviews it (row "New") and
 * clicks "Import 1 schema". Returns the correlation id and the exchange requests seen since the
 * click (counter started just before it).
 */
async function importOne(page: Page, name: string, strictStarted: boolean) {
  const filePath = writeLegacySchemaFile(path.join(test.info().outputDir, `${name}.json`), [
    legacySchemaDocument(name),
  ]);
  await page.getByRole("button", { name: "Import", exact: true }).first().click();
  const dialog = page.getByRole("dialog");
  await expect(dialog).toBeVisible({ timeout: 30_000 });
  await dialog.locator('input[type="file"]').setInputFiles(filePath);
  const review = dialog.getByRole("button", { name: "Review changes" });
  await expect(review).toBeEnabled({ timeout: 10_000 });
  await review.click();
  const row = dialog.locator(`[data-testid="import-review-row"][data-schema="${name}"]`);
  await expect(row.getByTestId("import-status-chip")).toHaveText("New", { timeout: 30_000 });

  const apply = page.waitForRequest(
    (r) =>
      r.method() === "POST" &&
      new URL(r.url()).pathname.toLowerCase().endsWith("/schema-exchange/import"),
    { timeout: 30_000 },
  );
  const exchange: Request[] = [];
  const onRequest = (r: Request) => {
    if (isExchange(r)) exchange.push(r);
  };
  page.on("request", onRequest);
  await dialog.getByRole("button", { name: "Import 1 schema", exact: true }).click();
  const applyRequest = await apply;
  const correlationId = (applyRequest.postDataJSON() as { messageCoRelationId: string })
    .messageCoRelationId;
  expect(correlationId).toBeTruthy();
  if (strictStarted) {
    await expect(dialog.getByTestId("import-started")).toBeVisible({ timeout: 15_000 });
  } else {
    // Test A runs unmocked: on dev the real notification can arrive before this check (fix-r6:
    // Done already showed "Import finished"), so "Import started" may already have been replaced.
    // Test B holds the frame and asserts "Import started" strictly.
    await expect(
      dialog.getByTestId("import-started").or(dialog.getByTestId("import-result")),
    ).toBeVisible({ timeout: 15_000 });
  }
  return { dialog, correlationId, exchange, stop: () => page.off("request", onRequest) };
}

test.describe("feature: import Done step with console built-in notifications (#114)", () => {
  test.setTimeout(300_000);

  test("console built-ins are subscribed and Done shows each result (#114 AC1, AC2)", async ({
    page,
  }) => {
    const frames: Array<{ at: number; text: string }> = [];
    await test.step("§10 A step 1: arm the window listener, the hub frame recorder and the Gets wait", async () => {
      await recordWindowEvents(page);
      page.on("websocket", (ws) => {
        if (!/notificationhub/i.test(ws.url())) return;
        ws.on("framereceived", (frame) => {
          const text = typeof frame.payload === "string" ? frame.payload : "";
          if (text.includes('"target":"schema-import"')) frames.push({ at: Date.now(), text });
        });
      });
    });

    // #114 A: after the step 1 instrumentation. Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);

    await test.step("§10 A step 2: Notification/Gets with includeConsoleBuiltIns has one schema-import configuration (H5, H6)", async () => {
      const gets = page.waitForResponse(
        (r) => {
          const url = new URL(r.url());
          return (
            r.request().method() === "GET" &&
            url.pathname.endsWith("/Notification/Gets") &&
            url.searchParams.get("includeConsoleBuiltIns") === "true"
          );
        },
        { timeout: 60_000 },
      );
      await openDataGateway(page);
      const response = await gets;
      const url = new URL(response.url());
      expect(url.searchParams.get("page")).toBe("0");
      expect(url.searchParams.get("pageSize")).toBe("100");
      expect(response.status()).toBe(200);
      const body = (await response.json()) as {
        configurations?: Array<{ notifyMethod?: string | null }>;
      };
      expect(
        (body.configurations ?? []).filter(
          (c) => c.notifyMethod?.toLowerCase() === "schema-import",
        ),
      ).toHaveLength(1);
    });

    for (const n of [1, 2, 3]) {
      const name = `dg_done_${ts}_${n}`;
      await test.step(`§10 A step 3 (n=${n}): import ${name}; Done shows it within 5 s of the hub frame (H7-H10, C4, C5)`, async () => {
        const { dialog, correlationId, exchange, stop } = await importOne(page, name, false);

        // 3.7: the hub frame carrying this import's id.
        let tFrame = 0;
        await expect
          .poll(
            () => {
              tFrame = frames.find((f) => f.text.includes(correlationId))?.at ?? 0;
              return tFrame;
            },
            { timeout: 60_000, message: "schema-import hub frame for this import" },
          )
          .toBeGreaterThan(0);

        // 3.8: within the 5 s budget measured from the frame.
        const budget = Math.max(0, 5_000 - (Date.now() - tFrame));
        await expect(dialog.getByTestId("import-result-created")).toContainText(name, {
          timeout: budget,
        });
        await expect(dialog.getByText("Import finished")).toBeVisible({ timeout: budget || 1 });
        const tDone = Date.now();

        // 3.9 (H10): no other result group.
        for (const group of ["updated", "unchanged", "skipped", "failed-indexes"]) {
          await expect(dialog.getByTestId(`import-result-${group}`)).toHaveCount(0);
        }

        // 3.10 (H7, C4): exactly one window event with this id.
        const events = await windowEvents(page);
        expect(events.filter((e) => e.correlationId === correlationId)).toHaveLength(1);

        // 3.11 (C5): exactly one apply POST and no preview or apply after it.
        stop();
        expect(exchange.map((r) => new URL(r.url()).pathname.split("/").pop())).toEqual(["import"]);

        // 3.12: the §5 budget evidence.
        test.info().annotations.push({
          type: "t_done-t_frame",
          description: `${name}: ${tDone - tFrame} ms (budget 5000 ms)`,
        });

        // 3.13.
        await dialog.getByRole("button", { name: "Close", exact: true }).last().click();
        await expect(dialog).toBeHidden({ timeout: 15_000 });
      });
    }

    await test.step("§10 A step 4: the last imported schema can be selected (H11)", async () => {
      expect(await selectSchema(page, `dg_done_${ts}_3`)).toBe(true);
    });
  });

  test("notifications of other imports leave Done waiting (#114 AC4)", async ({ page }) => {
    const name = `dg_done_${ts}_4`;
    let hold = true;
    const held: string[] = [];
    let client: WebSocketRoute | null = null;

    await test.step("§10 B step 1: route the notification hub, holding schema-import frames", async () => {
      await page.routeWebSocket(/notificationhub/i, (ws) => {
        client = ws;
        const server = ws.connectToServer();
        ws.onMessage((message) => server.send(message));
        server.onMessage((message) => {
          if (hold && typeof message === "string" && message.includes('"target":"schema-import"')) {
            held.push(message);
            return;
          }
          ws.send(message);
        });
      });
    });

    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    await openDataGateway(page);
    const { dialog, correlationId, stop } =
      await test.step("§10 B step 2: import dg_done_<ts>_4", () => importOne(page, name, true));
    stop();

    const dispatch = (payload: Record<string, unknown>) =>
      page.evaluate((p) => {
        window.dispatchEvent(
          new CustomEvent("schema-import", {
            detail: {
              method: "schema-import",
              message: {
                notificationId: `e2e-${Date.now()}`,
                configurationName: "schema-import",
                responseKey: "e2e",
                responseValue: "True",
                denormalizedPayload: JSON.stringify(p),
              },
              timestamp: new Date().toISOString(),
              config: { notifyMethod: "schema-import" },
            },
          }),
        );
      }, payload);
    const other = {
      IsSuccess: true,
      Created: ["X"],
      Updated: [],
      Unchanged: [],
      Skipped: [],
      FailedIndexes: [],
      Errors: [],
    };

    await test.step("§10 B step 3.1: another import's notification leaves Done waiting (C1)", async () => {
      await dispatch({ ...other, CorrelationId: `e2e-other-${ts}` });
      // Absence can only be observed over time (§10: wait 2 s).
      await page.waitForTimeout(2_000);
      await expect(dialog.getByTestId("import-started")).toBeVisible();
      await expect(dialog.getByTestId("import-result")).toHaveCount(0);
    });

    await test.step("§10 B step 3.2: a notification without CorrelationId leaves Done waiting (C2)", async () => {
      await dispatch(other);
      await page.waitForTimeout(2_000);
      await expect(dialog.getByTestId("import-started")).toBeVisible();
      await expect(dialog.getByTestId("import-result")).toHaveCount(0);
    });

    await test.step("§10 B steps 4-5: release the held real frame; Done shows the result within 5 s (C3)", async () => {
      await expect
        .poll(() => held.some((m) => m.includes(correlationId)), {
          timeout: 60_000,
          message: "the real schema-import frame was held",
        })
        .toBe(true);
      hold = false;
      for (const message of held.splice(0)) (client as unknown as WebSocketRoute).send(message);
      await expect(dialog.getByTestId("import-result-created")).toContainText(name, {
        timeout: 5_000,
      });
      await dialog.getByRole("button", { name: "Close", exact: true }).last().click();
      await expect(dialog).toBeHidden({ timeout: 15_000 });
    });
  });
});
