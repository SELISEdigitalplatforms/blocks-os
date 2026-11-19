import { afterEach, describe, expect, it } from "vitest";
import { stubOrigin } from "@/test-utils/stub-origin";
import { getAreaSwaggerUrl, isApiArea } from "./area-swagger";

type BlocksWindow = Window & { __BLOCKS_ENV__?: Record<string, string | undefined> };

describe("area-swagger", () => {
  let restoreOrigin: (() => void) | undefined;

  afterEach(() => {
    delete (window as BlocksWindow).__BLOCKS_ENV__;
    restoreOrigin?.();
    restoreOrigin = undefined;
  });

  it("opens the console's own Swagger UI on the area's document, not the old service host", () => {
    restoreOrigin = stubOrigin("https://dev-os.blocksdevelopers.com/data/storage");
    (window as BlocksWindow).__BLOCKS_ENV__ = {
      BLOCKS_DATA_BASE_URL: "https://dev-data.blocksdevelopers.com",
    };

    expect(getAreaSwaggerUrl("data")).toBe(
      "https://dev-os.blocksdevelopers.com/swagger/index.html?urls.primaryName=data",
    );
  });

  it("knows the five areas only", () => {
    expect(["os", "data", "logic", "localization", "monitor"].every(isApiArea)).toBe(true);
    expect(isApiArea("iam")).toBe(false);
  });
});
