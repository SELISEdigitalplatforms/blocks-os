import { describe, expect, it } from "vitest";
import { formatBytes, isLimitError, storageLevel, storagePercent } from "@/modules/logic/function-app/utils/limits";

const storage = (usedMb: number | null, quotaMb = 500) => ({ quotaMb, usedMb, checkedAt: null });

describe("storage level", () => {
  it("WarnsFrom80Percent_OverAtTheQuota_UnknownBeforeTheFirstCheck", () => {
    expect(storageLevel(storage(399))).toBe("ok");
    expect(storageLevel(storage(400))).toBe("warn");
    expect(storageLevel(storage(500))).toBe("over");
    expect(storageLevel(storage(null))).toBe("unknown");
    expect(storageLevel(undefined)).toBe("unknown");
    expect(storagePercent(storage(900))).toBe(100);
  });
});

describe("limit errors", () => {
  it("KnowsTheLimitCodes_AlsoInsideALogLine_ButNotOtherErrors", () => {
    expect(isLimitError("FN_DB_QUOTA")).toBe(true);
    expect(isLimitError("ctx.db refused: FN_DB_RATE_LIMIT too many calls")).toBe(true);
    expect(isLimitError("FN_DB_INVALID")).toBe(false);
    expect(isLimitError("FN_RESOURCE_TIMEOUT")).toBe(false);
    expect(isLimitError(null)).toBe(false);
  });
});

describe("formatBytes", () => {
  it("ShowsWholeKbAndMb", () => {
    expect(formatBytes(1024 * 1024)).toBe("1 MB");
    expect(formatBytes(256 * 1024)).toBe("256 KB");
    expect(formatBytes(900 * 1024)).toBe("900 KB");
  });
});
