import "@/modules/localization/i18n";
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

  it("key list posts to /api/localization/Key/Gets", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.fetchBlocksLanguageKey({ pageNumber: 1, pageSize: 10, searchKey: "", moduleIds: [] } as never);
    expect(lastUrl().pathname).toBe("/api/localization/Key/Gets");
    expect(lastUrl().origin).toBe(window.location.origin);
  });

  it("key timeline gets /api/localization/Key/GetTimeline with its query", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.getKeysTimeline({ pageNumber: 1, pageSize: 5, keyId: "k1" });
    expect(lastUrl().pathname).toBe("/api/localization/Key/GetTimeline");
    expect(lastUrl().searchParams.get("EntityId")).toBe("k1");
  });

  it("glossary get gets /api/localization/Glossary/Get?itemId=", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.getGlossaryById({ itemId: "g1" });
    expect(lastUrl().pathname).toBe("/api/localization/Glossary/Get");
    expect(lastUrl().searchParams.get("itemId")).toBe("g1");
  });

  it("glossary match posts under /api/localization/Glossary", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService
      .matchGlossary({ sourceText: "x", languageCode: "en-US" } as never)
      .catch(() => undefined);
    expect(lastUrl().pathname).toBe("/api/localization/Glossary/Match");
  });

  it("assistant suggestion posts to /api/localization/Assistant/GetTranslationSuggestion", async () => {
    const { languageManagerService } = await import("./language-manager.service");
    await languageManagerService.getTranslationSuggestion({
      sourceText: "Save",
      destinationLanguage: "German",
      currentLanguage: "English",
      temperature: 0.1,
    });
    expect(lastUrl().pathname).toBe("/api/localization/Assistant/GetTranslationSuggestion");
    expect(fetchMock.mock.calls.at(-1)?.[1]).toMatchObject({ method: "POST" });
  });

  it("AI models and settings (#375) use /api/localization/Assistant/Models and /Assistant/Settings", async () => {
    const { languageManagerService } = await import("./language-manager.service");

    await languageManagerService.getAiModels().catch(() => undefined);
    expect(lastUrl().pathname).toBe("/api/localization/Assistant/Models");
    expect(fetchMock.mock.calls.at(-1)?.[1]).toMatchObject({ method: "GET" });

    await languageManagerService.getAiSettings().catch(() => undefined);
    expect(lastUrl().pathname).toBe("/api/localization/Assistant/Settings");
    expect(fetchMock.mock.calls.at(-1)?.[1]).toMatchObject({ method: "GET" });

    await languageManagerService.saveAiSettings({ modelId: null }).catch(() => undefined);
    expect(lastUrl().pathname).toBe("/api/localization/Assistant/Settings");
    expect(fetchMock.mock.calls.at(-1)?.[1]).toMatchObject({ method: "POST", body: '{"modelId":null}' });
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
