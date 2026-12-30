import { describe, expect, it } from "vitest";
import { ageParts, countText, deadReasonKey, isGrowing, noticeOf, oldestAgeMs } from "@/modules/logic/function-app/components/events/inbox-model";
import type { IInboxOverview } from "@/modules/logic/function-app/types/inbox.types";

const overview = (patch: Partial<IInboxOverview> = {}): IInboxOverview => ({
  at: "2026-12-11T12:00:00Z",
  counts: Object.fromEntries(["queued", "retrying", "parked", "failed", "deadSends", "scheduled"].map((name) => [name, { count: 0, atLeast: false }])) as IInboxOverview["counts"],
  windowMinutes: 30,
  maxTries: 5,
  parkedKeepHours: 24,
  waiting: [],
  retrying: [],
  parked: [],
  deadSends: [],
  ...patch,
});
const NOW = Date.parse("2026-12-11T12:00:00Z");

describe("inbox model", () => {
  it("CappedCounts_ShowAPlus_AndNoAnswerShowsADash", () => {
    expect(countText({ count: 12, atLeast: false })).toBe("12");
    expect(countText({ count: 1000, atLeast: true })).toBe("1000+");
    expect(countText(undefined)).toBe("–");
  });

  it("Waiting_KeepsGrowing_OnlyAfterEnoughSteadyRises", () => {
    expect(isGrowing([1, 5, 9])).toBe(false);
    expect(isGrowing([2, 5, 8, 12, 15])).toBe(true);
    expect(isGrowing([2, 5, 8, 4, 15])).toBe(false);
    expect(isGrowing([10, 10, 11, 11, 12])).toBe(false);
  });

  it("OldestWaiting_OverTheBackgroundWindow_IsSlow_ElseGrowingOrNone", () => {
    const old = overview({ oldestQueuedAt: new Date(NOW - 31 * 60_000).toISOString() });
    const age = oldestAgeMs(old);
    expect(noticeOf(old, age, false)).toBe("slow");
    const fresh = overview({ oldestQueuedAt: new Date(NOW - 29 * 60_000).toISOString() });
    expect(noticeOf(fresh, oldestAgeMs(fresh), false)).toBe("none");
    expect(noticeOf(fresh, oldestAgeMs(fresh), true)).toBe("growing");
    expect(noticeOf(undefined, null, true)).toBe("none");
    expect(oldestAgeMs(overview())).toBeNull();
  });

  it("Ages_UseTheBiggestWholeUnit", () => {
    expect(ageParts(45_000)).toEqual({ key: "INBOX.AGE_SECONDS", value: 45 });
    expect(ageParts(5 * 60_000 + 59_000)).toEqual({ key: "INBOX.AGE_MINUTES", value: 5 });
    expect(ageParts(3 * 3_600_000)).toEqual({ key: "INBOX.AGE_HOURS", value: 3 });
    expect(ageParts(-5)).toEqual({ key: "INBOX.AGE_SECONDS", value: 0 });
  });

  it("DeadSendReasons_HaveAPlainText_AndUnknownOnesAreGeneric", () => {
    expect(deadReasonKey("too-many-tries")).toBe("INBOX.DEAD_REASON_TOO_MANY_TRIES");
    expect(deadReasonKey("refused")).toBe("INBOX.DEAD_REASON_REFUSED");
    expect(deadReasonKey("surprise")).toBe("INBOX.DEAD_REASON_OTHER");
  });
});
