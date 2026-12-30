import { expect, type Page, type TestInfo } from "@playwright/test";
import { test } from "../../../support/test-base";
import { openOsDashboard, openLmt } from "../../../support/os-helpers";
import {
  askAgent,
  expectAgentTurnEnded,
  installAgentCompletionStub,
  LMT_AGENT_ID,
  openAgentPanel,
  navigateToTracingFlow,
  walkTraceModesFlow,
  toggleGuidePanelFlow,
  openAiAgentSheetFlow,
  searchTracesFlow,
  filterTracesByServiceFlow,
  sortTracesByTimestampFlow,
  paginateTracesFlow,
  openTraceDetailsFlow,
  unknownTraceIdShowsNotFoundFlow,
} from "../../pages/logs-and-traces/tracing";
import {
  recordedAnswerSnippet,
  recordedConversationId,
  recordedPreamble,
  recordedSuggestions,
} from "../../pages/logs-and-traces/completion-stream.fixture";

// Tracing flow: navigate into the sub-section under Logs & Traces, walk the
// Hot/Cold/Archive trace modes, filter by Service, and open a trace into its
// span breakdown before closing with an invalid-trace-ID check.
// #402 (story #398) spec §10 part A: the Blocks Agent panel on Tracing calls Blocks Agents'
// /api/collaboration/completion (intercepted: D4 recording, D5 paused turn, D6 usage limit).

const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const DESKTOP = { width: 1280, height: 800 };
const PHONE = { width: 390, height: 844 };
const ACTION_NOT_AVAILABLE = "The agent needs an action that isn't available here.";
const NO_ANSWER = "The agent didn't return an answer. Please try again.";
const CREDITS_EXHAUSTED =
  "Your project has no AI credits left. Add credits to keep using the Blocks Agent.";
const GENERIC_ERROR = "Something went wrong. Please try again later.";

async function shot(page: Page, info: TestInfo, name: string) {
  const file = info.outputPath(`${name}.png`);
  await page.screenshot({ path: file });
  await info.attach(name, { path: file, contentType: "image/png" });
}
test.describe("flows", () => {
  test.beforeEach(async ({ page }) => {
    await openOsDashboard(page);
  });

  test("Tracing flow: navigate to Tracing", async ({ page }) => {
    test.setTimeout(180_000);

    const gotoLmtChild = async () => {
      const link = page.getByRole("link", { name: "Tracing" });
      if (await link.isVisible({ timeout: 3_000 })) {
        await link.click({ timeout: 10_000 });
        return;
      }
      await openLmt(page, "tracing");
    };

    await test.step("Navigate to Tracing", async () => {
      await navigateToTracingFlow(page);
    });

    await test.step("Cold and Archive trace modes show 'Coming soon', Hot has live data", async () => {
      await walkTraceModesFlow(page);
    });

    await test.step("The 'Guide' button opens the Trace Guide panel", async () => {
      await toggleGuidePanelFlow(page);
    });

    await test.step("The AI agent sheet opens", async () => {
      await openAiAgentSheetFlow(page);
    });

    await test.step("Search filters the traces list", async () => {
      await searchTracesFlow(page, "nonexistent-trace-marker-xyz");
    });

    await test.step("Filtering traces by Service narrows the results", async () => {
      await filterTracesByServiceFlow(page);
    });

    await test.step("Sort by the Timestamp column header", async () => {
      await sortTracesByTimestampFlow(page);
    });

    await test.step("Paginate the traces list, if more than one page exists", async () => {
      await paginateTracesFlow(page);
    });

    await test.step("Selecting a trace opens its detailed span breakdown", async () => {
      await openTraceDetailsFlow(page, gotoLmtChild);
    });

    await test.step("An unknown trace ID shows 'Trace not found', distinct from a load error", async () => {
      await unknownTraceIdShowsNotFoundFlow(page);
    });
  });

  test("#402 Blocks Agent on Tracing: completion stream, follow-up, paused turn, credits and errors", async ({
    page,
  }, testInfo) => {
    test.setTimeout(180_000);
    await page.setViewportSize(DESKTOP);
    const stub = await installAgentCompletionStub(page);

    try {
      await test.step("1. Open Tracing and the Blocks Agent panel", async () => {
        await navigateToTracingFlow(page);
        await openAgentPanel(page);
      });

      await test.step("2. The recorded stream renders the answer and its chips (H1, H3, H8, H9, H16)", async () => {
        const question = "How many errors in the last hour?";
        await askAgent(page, question);
        await expect(page.getByText(recordedAnswerSnippet)).toHaveCount(1);
        for (const suggestion of recordedSuggestions) {
          await expect(page.getByRole("button", { name: suggestion })).toBeVisible();
        }
        if (recordedPreamble !== null) {
          await expect(page.getByText(recordedPreamble)).toBeHidden();
        }
        expect(stub.requests).toHaveLength(1);
        const [first] = stub.requests;
        expect(first.agentId).toBe(LMT_AGENT_ID);
        expect(first.isTemporary).toBe(true);
        expect(first.isStream).toBe(true);
        expect(first.suggestions).toBe(true);
        expect(first).not.toHaveProperty("conversationId");
        const message = first.message as { id: string; content: string };
        expect(message.content).toBe(question);
        expect(message.id).toMatch(UUID_V4);
      });

      await test.step("8a. Screenshots of the done answer (§4.4)", async () => {
        await shot(page, testInfo, "402-done-answer-1280x800");
        await page.setViewportSize(PHONE);
        await shot(page, testInfo, "402-done-answer-390x844");
        await page.setViewportSize(DESKTOP);
      });

      await test.step("3. A chip sends a follow-up in the same conversation (H2, H9)", async () => {
        const followUp = recordedSuggestions[0] ?? "Show the slowest traces";
        if (recordedSuggestions.length > 0) {
          await page.getByRole("button", { name: followUp }).click();
          await expect(page.getByText(recordedAnswerSnippet)).toHaveCount(2, { timeout: 30_000 });
          await expectAgentTurnEnded(page);
        } else {
          await askAgent(page, followUp);
        }
        await expect(page.getByText(recordedAnswerSnippet)).toHaveCount(2);
        expect(stub.requests).toHaveLength(2);
        const second = stub.requests[1];
        expect(second.conversationId).toBe(recordedConversationId);
        expect(second).not.toHaveProperty("agentId");
        expect(second).not.toHaveProperty("isTemporary");
        expect((second.message as { content: string }).content).toBe(followUp);
      });

      await test.step("4. A turn paused for a person keeps its text and says so once (C9, D5)", async () => {
        stub.use("paused");
        await askAgent(page, "Paused question");
        await expect(page.getByText("E2E partial")).toBeVisible();
        await expect(page.getByText(ACTION_NOT_AVAILABLE)).toHaveCount(1);
        await expect(page.getByText(NO_ANSWER)).toHaveCount(0);
        await expect(page.getByRole("button", { name: "E2E late chip" })).toHaveCount(0);
      });

      await test.step("5. No credits left: message and link, never the raw error (H11, C5)", async () => {
        stub.use("usage_limit");
        await askAgent(page, "Another question");
        await expect(page.getByText(CREDITS_EXHAUSTED)).toBeVisible();
        await expect(page.getByText("E2E raw error")).toHaveCount(0);
        const link = page.getByRole("link", { name: "Open AI credits" });
        await expect(link).toBeVisible();
        await shot(page, testInfo, "402-credits-1280x800");
        await link.click();
        await expect(page).toHaveURL(/\/app\/[^/]+\/ai-credits$/, { timeout: 15_000 });
        await expect(page.getByRole("heading", { name: "AI Credits" })).toBeVisible({
          timeout: 15_000,
        });
      });

      await test.step("6. A failed request shows the generic error and re-enables the input (C6, C17)", async () => {
        await navigateToTracingFlow(page);
        await openAgentPanel(page);
        stub.use("server_error");
        await askAgent(page, "Hello");
        await expect(page.getByText(GENERIC_ERROR)).toBeVisible();
        expect(stub.requests).toHaveLength(5);
      });

      await test.step("7. The old query-lmt endpoint is never called (H13)", async () => {
        expect(stub.urls.filter((url) => url.includes("query-lmt"))).toEqual([]);
        expect(stub.urls.some((url) => url.includes("/api/collaboration/completion"))).toBe(true);
      });
    } finally {
      await stub.remove();
    }
  });
});
