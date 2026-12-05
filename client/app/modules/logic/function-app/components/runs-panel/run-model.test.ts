import { describe, expect, it } from "vitest";
import { filterRuns, linesOf, nextCursor, plainSentence, statusOf, statusParam, toRunRows } from "@/modules/logic/function-app/components/runs-panel/run-model";
import type { IFunctionRun } from "@/modules/logic/function-app/types/function-app.types";

const START = "2026-12-02T10:00:00Z";
const FUNCTION_ID = "create-order";
const LATER = "2026-12-02T11:00:00Z";
const EARLIER = "2026-12-02T09:00:00Z";

const run = (patch: Partial<IFunctionRun>): IFunctionRun => ({
  kind: "run",
  requestId: "r1",
  functionId: FUNCTION_ID,
  trigger: "http",
  status: "ok",
  durationMs: 100,
  coldStart: false,
  at: START,
  podName: "pod-a",
  ...patch,
});

describe("toRunRows", () => {
  it("NewestFirst_AndTheSameRunTwice_IsOneRow", () => {
    const rows = toRunRows([
      run({ requestId: "old", at: EARLIER }),
      run({ requestId: "new", at: LATER }),
      run({ requestId: "new", at: LATER }),
    ]);
    expect(rows.map((row) => row.requestId)).toEqual(["new", "old"]);
  });

  it("LateErrorRows_AreNotListedAsRuns", () => {
    const rows = toRunRows([run({ requestId: "a" }), run({ requestId: "a", kind: "error", status: "error" })]);
    expect(rows).toHaveLength(1);
    expect(rows[0].status).toBe("succeeded");
  });

  it("DurationBar_IsRelativeToTheSlowestRun_AndNeverInvisible", () => {
    const rows = toRunRows([run({ requestId: "a", durationMs: 1000 }), run({ requestId: "b", durationMs: 1 })]);
    expect(rows.find((row) => row.requestId === "a")?.durationPercent).toBe(100);
    expect(rows.find((row) => row.requestId === "b")?.durationPercent).toBe(4);
  });
});

describe("status, filter and paging", () => {
  it("StatusError_IsFailed", () => {
    expect(statusOf({ status: "ok" })).toBe("succeeded");
    expect(statusOf({ status: "error" })).toBe("failed");
  });

  it("FailedFilter_KeepsOnlyFailedRuns_AndIsSentToTheServerAsStatusError", () => {
    const rows = toRunRows([run({ requestId: "a" }), run({ requestId: "b", status: "error" })]);
    expect(filterRuns(rows, "failed").map((row) => row.requestId)).toEqual(["b"]);
    expect(filterRuns(rows, "all")).toHaveLength(2);
    expect(statusParam("failed")).toBe("error");
    expect(statusParam("all")).toBeUndefined();
  });

  it("NextPage_IsTheTimeOfTheLastRun_OnlyWhenThePageWasFull", () => {
    const runs = [run({ at: LATER }), run({ at: EARLIER })];
    expect(nextCursor(runs, 2)).toBe(EARLIER);
    expect(nextCursor(runs, 3)).toBeUndefined();
  });
});

describe("plainSentence", () => {
  it("FirstStoredError_WinsOverLogLinesAndTheCodeMeaning", () => {
    const rows = [
      run({ status: "error", errors: [{ code: "FN_X", message: " Expected a number " }], logs: [{ at: START, level: "error", message: "logged" }] }),
    ];
    expect(plainSentence("FN_DB_INVALID", rows)).toBe("Expected a number");
  });

  it("NoError_UsesTheFirstErrorLogLine_ThenThePlainMeaningOfTheCode", () => {
    const logged = [run({ status: "error", logs: [{ at: START, level: "info", message: "ignored" }, { at: "2026-12-02T10:00:01Z", level: "error", message: " boom " }] })];
    expect(plainSentence(null, logged)).toBe("boom");
    expect(plainSentence("FN_DB_TX_EXPIRED", [run({ status: "error" })])).toContain("10 seconds");
    expect(plainSentence(null, [])).toBe("The function stopped with an error.");
  });
});

describe("linesOf", () => {
  it("LinesOfAllRows_AreOrderedOldestFirst", () => {
    const rows = [
      run({ logs: [{ at: "2026-12-02T10:00:05Z", level: "info", message: "late" }] }),
      run({ kind: "error", logs: [{ at: "2026-12-02T10:00:01Z", level: "info", message: "early" }] }),
    ];
    expect(linesOf(rows).map((line) => line.message)).toEqual(["early", "late"]);
  });
});
