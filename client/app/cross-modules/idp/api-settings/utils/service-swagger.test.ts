import { afterEach, describe, expect, it } from "vitest";
import { stubOrigin } from "@/test-utils/stub-origin";
import { getServiceBaseUrl, getServiceSwaggerUrl } from "./service-swagger";

type BlocksWindow = Window & { __BLOCKS_ENV__?: Record<string, string | undefined> };

describe("service-swagger", () => {
  let restoreOrigin: (() => void) | undefined;

  afterEach(() => {
    delete (window as BlocksWindow).__BLOCKS_ENV__;
    restoreOrigin?.();
    restoreOrigin = undefined;
  });

  describe("getServiceBaseUrl", () => {
    it("prefers an absolute endpoint base url and trims trailing slashes", () => {
      expect(getServiceBaseUrl("blocks-iam", "https://iam.example.com/")).toBe(
        "https://iam.example.com",
      );
    });

    it("resolves a known service from the runtime env, stripping the blocks- prefix", () => {
      (window as BlocksWindow).__BLOCKS_ENV__ = {
        BLOCKS_IAM_BASE_URL: "https://iam.env/",
      };
      expect(getServiceBaseUrl("blocks-iam")).toBe("https://iam.env");
    });

    it("returns an empty string for an unknown service", () => {
      expect(getServiceBaseUrl("blocks-unknown")).toBe("");
    });

    it("ignores a non-absolute baseUrl and falls back to env resolution", () => {
      (window as BlocksWindow).__BLOCKS_ENV__ = {
        BLOCKS_LOGIC_BASE_URL: "https://logic.env",
      };
      expect(getServiceBaseUrl("blocks-logic", "/relative/path")).toBe("https://logic.env");
    });

    it("resolves blocks-os to the serving origin rather than the injected env", () => {
      restoreOrigin = stubOrigin("https://dev-os-546.blocksdevelopers.com/app/console");
      (window as BlocksWindow).__BLOCKS_ENV__ = {
        BLOCKS_OS_BASE_URL: "https://dev-os.blocksdevelopers.com:5000",
      };
      expect(getServiceSwaggerUrl("blocks-os")).toBe(
        "https://dev-os-546.blocksdevelopers.com/swagger/index.html?urls.primaryName=os",
      );
    });
  });

  describe("getServiceSwaggerUrl", () => {
    it.each(["blocks-data", "blocks-logic", "blocks-localization", "blocks-monitor"])(
      "opens the public gateway's Swagger UI on the area document for %s, even with an old host base url",
      (service) => {
        restoreOrigin = stubOrigin("https://dev-os.blocksdevelopers.com/api-settings");
        const area = service.replace("blocks-", "");
        (window as BlocksWindow).__BLOCKS_ENV__ = {
          BLOCKS_PUBLIC_API_BASE_URL: "https://dev-api.blocksdevelopers.com",
          [`BLOCKS_${area.toUpperCase()}_BASE_URL`]: `https://dev-${area}.blocksdevelopers.com`,
        };
        expect(getServiceSwaggerUrl(service, `https://dev-${area}.blocksdevelopers.com/`)).toBe(
          `https://dev-api.blocksdevelopers.com/${area}/v4/swagger/index.html?urls.primaryName=${area}`,
        );
      },
    );

    it("keeps an external service on its own host", () => {
      (window as BlocksWindow).__BLOCKS_ENV__ = { BLOCKS_IAM_BASE_URL: "https://dev-iam.env" };
      expect(getServiceSwaggerUrl("blocks-iam")).toBe("https://dev-iam.env/swagger/index.html");
    });

    it("appends the swagger path when a base url resolves", () => {
      expect(getServiceSwaggerUrl("iam", "https://iam.example.com")).toBe(
        "https://iam.example.com/swagger/index.html",
      );
    });

    it("returns an empty string when the base url cannot be resolved", () => {
      expect(getServiceSwaggerUrl("unknown-service")).toBe("");
    });
  });
});
