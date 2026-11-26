import { afterEach, describe, expect, it } from "vitest";
import { stubOrigin } from "@/test-utils/stub-origin";
import { API_AREAS, getAreaSwaggerUrl, isApiArea } from "./area-swagger";

type BlocksWindow = Window & { __BLOCKS_ENV__?: Record<string, string | undefined> };

describe("area-swagger", () => {
  let restoreOrigin: (() => void) | undefined;

  afterEach(() => {
    delete (window as BlocksWindow).__BLOCKS_ENV__;
    restoreOrigin?.();
    restoreOrigin = undefined;
  });

  it.each(API_AREAS)(
    "opens the public gateway's Swagger UI for %s on that area's document",
    (area) => {
      restoreOrigin = stubOrigin("https://dev-os.blocksdevelopers.com/data/storage");
      (window as BlocksWindow).__BLOCKS_ENV__ = {
        BLOCKS_PUBLIC_API_BASE_URL: "https://dev-api.blocksdevelopers.com/",
        BLOCKS_DATA_BASE_URL: "https://dev-data.blocksdevelopers.com",
      };

      expect(getAreaSwaggerUrl(area)).toBe(
        `https://dev-api.blocksdevelopers.com/${area}/v4/swagger/index.html?urls.primaryName=${area}`,
      );
    },
  );

  it.each([undefined, "", "__BLOCKS_PUBLIC_API_BASE_URL__"])(
    "falls back to the console's own Swagger UI when the public API base url is %j",
    (publicApi) => {
      restoreOrigin = stubOrigin("http://localhost:5173/monitor");
      (window as BlocksWindow).__BLOCKS_ENV__ = { BLOCKS_PUBLIC_API_BASE_URL: publicApi };

      expect(getAreaSwaggerUrl("monitor")).toBe(
        "http://localhost:5173/swagger/index.html?urls.primaryName=monitor",
      );
    },
  );

  it("knows the five areas only", () => {
    expect(["os", "data", "logic", "localization", "monitor"].every(isApiArea)).toBe(true);
    expect(isApiArea("iam")).toBe(false);
  });
});
