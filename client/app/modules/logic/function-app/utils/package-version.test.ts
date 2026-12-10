import { describe, expect, it } from "vitest";
import { pickLatestVersion } from "@/modules/logic/function-app/utils/package-version";

describe("pickLatestVersion", () => {
  it("TakesTheLatestTagWhenSet", () => {
    expect(pickLatestVersion({ latest: "2.0.0", versions: ["1.0.0", "2.0.0", "3.0.0-beta.1"] })).toBe("2.0.0");
  });

  it("KeepsTheLatestTagWhenItIsAlreadyTheLastListed", () => {
    expect(pickLatestVersion({ latest: "3.1.0", versions: ["3.0.0", "3.1.0"] })).toBe("3.1.0");
  });

  it("FallsBackToTheLastListedVersionWithoutATag", () => {
    expect(pickLatestVersion({ latest: null, versions: ["1.0.0", "1.1.0"] })).toBe("1.1.0");
  });

  it("TakesAPrereleaseAsListedWhenThereIsNoTag", () => {
    expect(pickLatestVersion({ latest: null, versions: ["1.0.0", "2.0.0-beta.3"] })).toBe("2.0.0-beta.3");
  });

  it("DoesNotPreferAPrereleaseOverTheTag", () => {
    expect(pickLatestVersion({ latest: "1.0.0", versions: ["1.0.0", "2.0.0-rc.1"] })).toBe("1.0.0");
  });

  it("ReturnsNullForAnEmptyList", () => {
    expect(pickLatestVersion({ latest: null, versions: [] })).toBeNull();
  });

  it("ReturnsNullForBlankVersions", () => {
    expect(pickLatestVersion({ latest: "", versions: [] })).toBeNull();
    expect(pickLatestVersion({ latest: null, versions: [""] })).toBeNull();
  });

  it("PassesAnInvalidVersionStringThrough", () => {
    expect(pickLatestVersion({ latest: null, versions: ["not-a-version"] })).toBe("not-a-version");
  });
});
