import { describe, expect, it } from "vitest";
import type { IAppLogLine } from "@/modules/logic/function-app/types/app-log.types";
import { callOf, matchesFilter, mergeLines, NO_FILTER, parseLiveLine } from "@/modules/logic/function-app/utils/app-log";

const line = (over: Partial<IAppLogLine> = {}): IAppLogLine => ({
  id: "a",
  at: "2026-12-10T10:00:00.000Z",
  kind: "log",
  level: "info",
  functionId: "orders",
  pod: "p1",
  message: "hello",
  ...over,
});

describe("mergeLines", () => {
  it("puts the oldest first and drops a line that came from both the history and the stream", () => {
    const history = [line({ id: "mongo-id" })];
    const live = [line({ id: "p1:1" }), line({ id: "p1:2", at: "2026-12-10T10:00:01.000Z", message: "later" })];
    expect(mergeLines(history, live).map((item) => item.message)).toEqual(["hello", "later"]);
  });

  it("keeps at most max rows, the newest", () => {
    const many = Array.from({ length: 10 }, (_, index) => line({ id: `${index}`, at: `2026-12-10T10:00:0${index}.000Z`, message: `m${index}` }));
    expect(mergeLines([], many, 3).map((item) => item.message)).toEqual(["m7", "m8", "m9"]);
  });
});

describe("matchesFilter", () => {
  it("checks function, level, kind and text (not case sensitive)", () => {
    expect(matchesFilter(line(), NO_FILTER)).toBe(true);
    expect(matchesFilter(line(), { ...NO_FILTER, functionId: "other" })).toBe(false);
    expect(matchesFilter(line(), { ...NO_FILTER, level: "error" })).toBe(false);
    expect(matchesFilter(line(), { ...NO_FILTER, kind: "call" })).toBe(false);
    expect(matchesFilter(line({ message: "Payment FAILED" }), { ...NO_FILTER, q: "failed" })).toBe(true);
  });
});

describe("callOf and parseLiveLine", () => {
  it("reads the facts of a call line, and nothing from other lines or bad data", () => {
    const call = line({ kind: "call", data: { method: "GET", path: "/a", status: 401, durationMs: 3, coldStart: true } });
    expect(callOf(call)).toEqual({ method: "GET", path: "/a", status: 401, durationMs: 3, coldStart: true });
    expect(callOf(line())).toBeNull();
    expect(callOf(line({ kind: "call", data: "x" }))).toBeNull();
  });

  it("refuses data that is not a log line", () => {
    expect(parseLiveLine("nope")).toBeNull();
    expect(parseLiveLine(JSON.stringify({ message: "x" }))).toBeNull();
    expect(parseLiveLine(JSON.stringify(line()))?.message).toBe("hello");
  });
});
