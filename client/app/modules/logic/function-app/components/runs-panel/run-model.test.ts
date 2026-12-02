import { describe, expect, it } from "vitest";
import { filterRuns, plainSentence, statusOf, toRunRows } from "@/modules/logic/function-app/components/runs-panel/run-model";
import type { IRunLogLine, IRunRecord } from "@/modules/logic/function-app/types/function-app.types";

const run = (patch: Partial<IRunRecord>): IRunRecord => ({
  requestId: "r1",
  functionId: "create-order",
  trigger: "http",
  outcome: "ok",
  durationMs: 100,
  coldStart: false,
  bytesIn: 0,
  bytesOut: 0,
  endedAt: "2026-12-02T10:00:00Z",
  podName: "pod-a",
  ...patch,
});

const line = (patch: Partial<IRunLogLine>): IRunLogLine => ({
  requestId: "r1",
  functionId: "create-order",
  level: "info",
  message: "hello",
  at: "2026-12-02T10:00:00Z",
  seq: 1,
  podName: "pod-a",
  ...patch,
});

describe("toRunRows", () => {
  it("NewestFirst_AndTheSameRunFromTwoReports_IsOneRow", () => {
    const rows = toRunRows([
      run({ requestId: "old", endedAt: "2026-12-02T09:00:00Z" }),
      run({ requestId: "new", endedAt: "2026-12-02T11:00:00Z" }),
      run({ requestId: "new", endedAt: "2026-12-02T11:00:00Z" }),
    ]);
    expect(rows.map((row) => row.requestId)).toEqual(["new", "old"]);
  });

  it("DurationBar_IsRelativeToTheSlowestRun_AndNeverInvisible", () => {
    const rows = toRunRows([run({ requestId: "a", durationMs: 1000 }), run({ requestId: "b", durationMs: 1 })]);
    expect(rows.find((row) => row.requestId === "a")?.durationPercent).toBe(100);
    expect(rows.find((row) => row.requestId === "b")?.durationPercent).toBe(4);
  });
});

describe("status and filters", () => {
  it("OutcomeError_IsFailed_AndRunningIsKept", () => {
    expect(statusOf({ outcome: "ok" })).toBe("succeeded");
    expect(statusOf({ outcome: "error" })).toBe("failed");
    expect(statusOf({ outcome: "running" })).toBe("running");
    expect(statusOf({ outcome: "something-new" })).toBe("failed");
  });

  it("FailedFilter_KeepsOnlyFailedRuns", () => {
    const rows = toRunRows([run({ requestId: "a" }), run({ requestId: "b", outcome: "error" }), run({ requestId: "c", outcome: "running" })]);
    expect(filterRuns(rows, "failed").map((row) => row.requestId)).toEqual(["b"]);
    expect(filterRuns(rows, "running").map((row) => row.requestId)).toEqual(["c"]);
    expect(filterRuns(rows, "all")).toHaveLength(3);
  });
});

describe("plainSentence", () => {
  it("FirstErrorLogLine_WinsOverTheCodeMeaning", () => {
    expect(plainSentence("FN_DB_INVALID", [line({ message: "ignored" }), line({ level: "error", message: " Expected a number " })])).toBe("Expected a number");
  });

  it("NoErrorLine_UsesThePlainMeaningOfTheCode_OrAGenericSentence", () => {
    expect(plainSentence("FN_DB_TX_EXPIRED", [])).toContain("10 seconds");
    expect(plainSentence(null, [])).toBe("The function stopped with an error.");
  });
});
