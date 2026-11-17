import "@/modules/localization/i18n";
import { beforeEach, describe, expect, it, vi } from "vitest";

const refresh = vi.hoisted(() => vi.fn());
vi.mock("@/lib/auth/refresh-oidc-session", () => ({ refreshOidcSession: refresh }));

import { ensureLocalizationSession } from "./session-refresh";

describe("ensureLocalizationSession", () => {
  beforeEach(() => {
    refresh.mockReset();
  });

  it("delegates to the shared refreshOidcSession", async () => {
    refresh.mockResolvedValue(undefined);
    await ensureLocalizationSession();
    expect(refresh).toHaveBeenCalledTimes(1);
  });

  it("passes the shared refresh failure on", async () => {
    refresh.mockImplementation(() => Promise.reject(new Error("OIDC session refresh failed: HTTP 401")));
    await expect(ensureLocalizationSession()).rejects.toThrow("HTTP 401");
  });
});
