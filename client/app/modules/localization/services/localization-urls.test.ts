import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Deliberately does NOT mock the http module: the console's localization calls go to /api/localization/<same path as
// before>, on the console's own origin (the old console called <BLOCKS_LOCALIZATION_BASE_URL>/api/<path>).
const fetchMock = vi.fn();

const lastRaw = (): string => {
  const [input] = fetchMock.mock.calls.at(-1) as [string | URL | Request];
  return String(input instanceof Request ? input.url : input);
};
const lastUrl = (): URL => new URL(lastRaw(), window.location.origin);

describe("localization call urls", () => {
  beforeEach(() => {
    vi.resetModules();
    fetchMock.mockReset();
    fetchMock.mockImplementation(
      async () =>
        new Response(JSON.stringify([]), {
          status: 200,
          headers: { "content-type": "application/json" },
        }),
    );
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("module list gets /api/localization/Module/GetModulesForCurrentTenant", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.fetchBlocksLanguageModules();
    expect(lastUrl().pathname).toBe("/api/localization/Module/GetModulesForCurrentTenant");
    expect(lastUrl().origin).toBe(window.location.origin);
  });

  it("webhook config gets /api/localization/Config/GetWebHookForCurrentTenant", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.getWebhook();
    expect(lastUrl().pathname).toBe("/api/localization/Config/GetWebHookForCurrentTenant");
  });

  it("webhook save posts to /api/localization/Config/SaveWebHook", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.saveWebhook({ url: "https://x.test", isEnabled: true } as never);
    expect(lastUrl().pathname).toBe("/api/localization/Config/SaveWebHook");
    expect((fetchMock.mock.calls.at(-1)?.[1] as RequestInit | undefined)?.method ?? "POST").toBe("POST");
  });

  it("glossary list posts or gets under /api/localization/Glossary", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService
      .fetchGlossaries({ page: 1, pageSize: 10 } as never)
      .catch(() => undefined);
    expect(lastUrl().pathname.startsWith("/api/localization/Glossary/")).toBe(true);
  });

  it("every endpoint constant is a path below /Key, /Module, /Language, /Assistant, /Config or /Glossary, with no /api prefix", async () => {
    const endpoints = await import("../constants/endpoint.constant");
    const all = [
      ...Object.values(endpoints.LANGUAGE_KEY_ENDPOINTS),
      ...Object.values(endpoints.LANGUAGE_MODULE_ENDPOINTS),
      ...Object.values(endpoints.LANGUAGE_ENDPOINTS),
      ...Object.values(endpoints.LANGUAGE_ASSISTANT_ENDPOINTS),
      ...Object.values(endpoints.CONFIG_ENDPOINTS),
      ...Object.values(endpoints.GLOSSARY_ENDPOINTS),
    ];
    expect(all.length).toBeGreaterThan(30);
    for (const path of all) {
      expect(path).toMatch(/^\/(Key|Module|Language|Assistant|Config|Glossary)\//);
    }
  });
});
