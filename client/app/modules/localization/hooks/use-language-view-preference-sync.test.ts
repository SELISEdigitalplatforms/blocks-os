import { act, renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { useLanguageViewStore } from "@/modules/localization/store/use-language-view-store";
import { userPreferenceService } from "@/services/user-preference.service";
import { SAVE_DELAY_MS, useLanguageViewPreferenceSync } from "./use-language-view-preference-sync";

vi.mock("@/services/user-preference.service", () => ({
  userPreferenceService: { get: vi.fn(), save: vi.fn() },
}));

const get = vi.mocked(userPreferenceService.get);
const save = vi.mocked(userPreferenceService.save);

const signIn = (sub: string) =>
  useAuthStore.setState({ isAuthenticated: true, user: { sub } } as never);
const view = (selectedLanguages: string[], selectedOptionalColumns: string[] = []) => ({
  selectedLanguages,
  selectedOptionalColumns,
});
const json = (languages: string[], columns: string[] = []) =>
  JSON.stringify(view(languages, columns));
const stored = () => {
  const { selectedLanguages, selectedOptionalColumns } = useLanguageViewStore.getState();
  return view(selectedLanguages, selectedOptionalColumns);
};
/** The store as the table leaves it after opening a project with nothing in the cookie. */
const openProject = (tenantId: string, local?: ReturnType<typeof view>) =>
  useLanguageViewStore.setState({
    tenantId,
    ...(local ?? view([])),
    isHydrated: true,
    hasStoredViewSettings: Boolean(local),
  });

/** Lets the load's promise chain settle. */
const settle = () => act(async () => {});

describe("useLanguageViewPreferenceSync", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.clearAllMocks();
    save.mockResolvedValue({ isSuccess: true });
    useLanguageViewStore.setState({
      tenantId: "",
      ...view([]),
      isHydrated: false,
      hasStoredViewSettings: false,
    });
    useAuthStore.setState({ isAuthenticated: false, user: null } as never);
  });
  afterEach(() => vi.useRealTimers());

  it("does nothing, and doesn't hold the table back, until someone is signed in", () => {
    openProject("p1");
    const { result } = renderHook(() => useLanguageViewPreferenceSync("p1"));
    expect(get).not.toHaveBeenCalled();
    expect(result.current).toBe(true);
  });

  it("does nothing without a project", () => {
    signIn("u1");
    const { result } = renderHook(() => useLanguageViewPreferenceSync(""));
    expect(get).not.toHaveBeenCalled();
    expect(result.current).toBe(true);
  });

  it("holds the table back until the load settles", async () => {
    signIn("u1");
    openProject("p1");
    let resolve: (value: string | null) => void = () => undefined;
    get.mockReturnValue(new Promise((r) => (resolve = r)));

    const { result } = renderHook(() => useLanguageViewPreferenceSync("p1"));
    expect(result.current).toBe(false);

    resolve(null);
    await settle();
    expect(result.current).toBe(true);
  });

  it("takes the server's view for the project over the cookie's", async () => {
    signIn("u1");
    openProject("p1", view(["en-US"]));
    get.mockResolvedValue(json(["de-DE", "fr-FR"], ["completeness"]));

    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(get).toHaveBeenCalledWith("language-view:p1");
    expect(stored()).toEqual(view(["de-DE", "fr-FR"], ["completeness"]));
    expect(useLanguageViewStore.getState().hasStoredViewSettings).toBe(true);
    expect(save).not.toHaveBeenCalled();
  });

  it("drops entries in the server's view that aren't valid", async () => {
    signIn("u1");
    openProject("p1");
    get.mockResolvedValue(json(["de-DE", "nope"], ["completeness", "bogus"]));

    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(stored()).toEqual(view(["de-DE"], ["completeness"]));
  });

  it("uploads the cookie's view once when nothing is saved", async () => {
    signIn("u1");
    openProject("p1", view(["en-US"], ["createDate"]));
    get.mockResolvedValue(null);

    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(save).toHaveBeenCalledTimes(1);
    expect(save).toHaveBeenCalledWith("language-view:p1", json(["en-US"], ["createDate"]));
  });

  it("uploads nothing when neither the server nor the cookie has a view", async () => {
    signIn("u1");
    openProject("p1");
    get.mockResolvedValue(null);

    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(save).not.toHaveBeenCalled();
  });

  it("ignores a saved value that isn't a view", async () => {
    signIn("u1");
    openProject("p1", view(["en-US"]));
    get.mockResolvedValue('{"something":"else"}');

    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(stored()).toEqual(view(["en-US"]));
    expect(save).toHaveBeenCalledWith("language-view:p1", json(["en-US"]));
  });

  it("saves a change shortly after the last click, as one save", async () => {
    signIn("u1");
    openProject("p1");
    get.mockResolvedValue(json(["en-US"]));
    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    act(() => {
      useLanguageViewStore.getState().toggleLanguage("de-DE");
      useLanguageViewStore.getState().toggleOptionalColumn("completeness");
    });
    expect(save).not.toHaveBeenCalled();

    await act(async () => {
      vi.advanceTimersByTime(SAVE_DELAY_MS);
    });
    expect(save).toHaveBeenCalledTimes(1);
    expect(save).toHaveBeenCalledWith(
      "language-view:p1",
      json(["en-US", "de-DE"], ["completeness"]),
    );
  });

  it("doesn't save a change that puts things back as saved", async () => {
    signIn("u1");
    openProject("p1");
    get.mockResolvedValue(json(["en-US"]));
    renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    act(() => {
      useLanguageViewStore.getState().toggleLanguage("de-DE");
      useLanguageViewStore.getState().toggleLanguage("de-DE");
    });
    await act(async () => {
      vi.advanceTimersByTime(SAVE_DELAY_MS);
    });
    expect(save).not.toHaveBeenCalled();
  });

  it("keeps the cookie in charge when the server is unreachable, and saves the next change", async () => {
    signIn("u1");
    openProject("p1", view(["en-US"]));
    get.mockRejectedValue(new Error("offline"));
    const { result } = renderHook(() => useLanguageViewPreferenceSync("p1"));
    await settle();

    expect(result.current).toBe(true);
    expect(stored()).toEqual(view(["en-US"]));

    act(() => useLanguageViewStore.getState().toggleLanguage("fr-FR"));
    await act(async () => {
      vi.advanceTimersByTime(SAVE_DELAY_MS);
    });
    expect(save).toHaveBeenCalledWith("language-view:p1", json(["en-US", "fr-FR"]));
  });

  it("sends a waiting change at once when the project changes", async () => {
    signIn("u1");
    openProject("p1");
    get.mockResolvedValue(json(["en-US"]));
    const { rerender } = renderHook(({ tenantId }) => useLanguageViewPreferenceSync(tenantId), {
      initialProps: { tenantId: "p1" },
    });
    await settle();

    act(() => useLanguageViewStore.getState().toggleLanguage("de-DE"));
    rerender({ tenantId: "p2" });

    expect(save).toHaveBeenCalledWith("language-view:p1", json(["en-US", "de-DE"]));
    expect(get).toHaveBeenLastCalledWith("language-view:p2");
  });

  it("doesn't apply a load for a project that is no longer open", async () => {
    signIn("u1");
    openProject("p1", view(["en-US"]));
    get.mockResolvedValue(json(["de-DE"]));
    renderHook(() => useLanguageViewPreferenceSync("p1"));
    act(() => useLanguageViewStore.setState({ tenantId: "p2" }));
    await settle();

    expect(stored()).toEqual(view(["en-US"]));
  });
});
