import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { USER_PREFERENCE_ENDPOINTS, UserPreferenceService } from "./user-preference.service";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());
vi.mock("@/lib/runtime-env", () => ({ getRuntimeEnv: vi.fn() }));

const ABS = { absoluteUrl: true };
const BASE = "https://dev-os.blocksdevelopers.com";

describe("UserPreferenceService", () => {
  const service = new UserPreferenceService();

  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(getRuntimeEnv).mockImplementation((key) =>
      key === "BLOCKS_OS_BASE_URL" ? `${BASE}/` : "",
    );
  });

  it("gets the caller's value for a key from the blocks-os server", async () => {
    vi.mocked(http.get).mockResolvedValue({ key: "language-view:p1", value: "{}" });

    await expect(service.get("language-view:p1")).resolves.toBe("{}");
    expect(http.get).toHaveBeenCalledWith(
      `${BASE}${USER_PREFERENCE_ENDPOINTS.GET}?key=language-view%3Ap1`,
      undefined,
      ABS,
    );
  });

  it("reads a key never saved as null", async () => {
    vi.mocked(http.get).mockResolvedValue({ key: "language-view:p1", value: null });
    await expect(service.get("language-view:p1")).resolves.toBeNull();
  });

  it("saves a key's value for the caller", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true });

    await service.save("language-view:p1", '{"selectedLanguages":[]}');
    expect(http.post).toHaveBeenCalledWith(
      `${BASE}${USER_PREFERENCE_ENDPOINTS.SAVE}`,
      { key: "language-view:p1", value: '{"selectedLanguages":[]}' },
      undefined,
      ABS,
    );
  });

  it("fails without a blocks-os base URL instead of calling a relative path", async () => {
    vi.mocked(getRuntimeEnv).mockReturnValue("");
    await expect(service.get("language-view:p1")).rejects.toThrow(/BLOCKS_OS_BASE_URL/);
    expect(http.get).not.toHaveBeenCalled();
  });
});
