import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { toast } from "@/hooks/use-toast";
import { KeyDetails } from "./key-details";

let params: Record<string, string> = { keyId: "k1" };
const translateKeyAsync = vi.fn();

vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useParams: () => params,
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/components/view-details/view-details", () => ({
  default: () => <div>ViewDetailsStub</div>,
}));
vi.mock("../timeline/timeline", () => ({
  default: ({ events }: { events: { description: string }[] }) => (
    <div>
      {events.map((e, i) => (
        <div key={i}>desc:{e.description}</div>
      ))}
    </div>
  ),
}));
vi.mock("@/modules/localization/components/modals/delete-language-key/delete-language-key", () => ({
  default: () => <div>DeleteKeyStub</div>,
}));
vi.mock("@/modules/localization/components/modals/gpt-prompt/gpt-prompt", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetBlocksLanguageKeyById: vi.fn(),
  useGetLanguageKeysTimeline: vi.fn(),
  useGetLanguages: vi.fn(),
  useTranslateKey: vi.fn(),
  useTranslateKeyWithPolling: vi.fn(() => ({ checkNow: vi.fn() })),
  fetchKeyTranslationBaseline: vi.fn(),
}));

const h = vi.mocked(hooks);

const keyData = {
  itemId: "k1",
  keyName: "greeting",
  moduleId: "m1",
  resources: [],
  routes: [],
  glossaryIds: [],
  context: "ctx",
};

const route = "/app/abc/services/language/translations/k1";

describe("key-details (extra coverage)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.useGetLanguages.mockReturnValue({
      data: [{ itemId: "l1", languageName: "German", languageCode: "de-DE", isDefault: true }],
    } as never);
    params = { keyId: "k1" };
    h.useGetBlocksLanguageKeyById.mockReturnValue({ data: keyData } as never);
    h.useGetLanguageKeysTimeline.mockReturnValue({
      data: { totalCount: 0, timelines: [] },
      isLoading: false,
    } as never);
    h.useTranslateKey.mockReturnValue({
      isPending: false,
      mutateAsync: translateKeyAsync,
    } as never);
    h.useTranslateKeyWithPolling.mockReturnValue({ checkNow: vi.fn() });
    h.fetchKeyTranslationBaseline.mockResolvedValue({
      keyId: "k1",
      baselineLastUpdateDate: "2026-11-23T10:00:00Z",
    });
  });

  it("maps every timeline log type to a description", async () => {
    const logTypes = [
      "TranslateAll",
      "TranslateKey",
      "KeyController.Save",
      "UilmImport.Update",
      "UilmImport.Insert",
      "KeyController.Delete",
      "KeyController.Create",
      "Rollback",
      "Published",
      "PublishFailed",
      "EnvironmentDataMigration",
      "SomethingUnknown",
    ];
    h.useGetLanguageKeysTimeline.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: logTypes.length,
        timelines: logTypes.map((logFrom, i) => ({
          itemId: `t${i}`,
          logFrom,
          userName: "Alice",
          userId: "u1",
          createDate: "2026-01-01T10:00:00Z",
        })),
      },
    } as never);
    renderWithProviders(<KeyDetails />, {
      route,
      searchParams: "?translationActivity=history",
    });
    expect(await screen.findByText("desc:Updated by translate all")).toBeTruthy();
    expect(screen.getByText("desc:Auto-translated by Alice")).toBeTruthy();
    expect(screen.getByText("desc:Updated manually by Alice.")).toBeTruthy();
    expect(screen.getByText("desc:Key deleted by Alice.")).toBeTruthy();
    expect(screen.getByText("desc:Key created by Alice.")).toBeTruthy();
    expect(screen.getByText("desc:Translate rolled back by Alice.")).toBeTruthy();
    expect(screen.getByText("desc:Key has been published by Alice.")).toBeTruthy();
    expect(screen.getByText("desc:Key failed to publish.")).toBeTruthy();
    expect(screen.getByText("desc:A translation update action occurred.")).toBeTruthy();
  });

  it("renders an empty message when a history page has no changes", () => {
    renderWithProviders(<KeyDetails />, {
      route,
      searchParams: "?translationActivity=history",
    });
    expect(screen.getByText("No changes found for this page.")).toBeTruthy();
  });

  it("shows a loading message while the timeline loads", () => {
    h.useGetLanguageKeysTimeline.mockReturnValue({
      data: undefined,
      isLoading: true,
    } as never);
    renderWithProviders(<KeyDetails />, {
      route,
      searchParams: "?translationActivity=history",
    });
    expect(screen.getByText("Loading timeline…")).toBeTruthy();
  });

  it("renders pagination when the timeline exceeds one page", () => {
    h.useGetLanguageKeysTimeline.mockReturnValue({
      isLoading: false,
      data: {
        totalCount: 50,
        timelines: [
          {
            itemId: "t1",
            logFrom: "KeyController.Create",
            userName: "Alice",
            userId: "u1",
            createDate: "2026-01-01T10:00:00Z",
          },
        ],
      },
    } as never);
    renderWithProviders(<KeyDetails />, {
      route,
      searchParams: "?translationActivity=history",
    });
    expect(screen.getByText(/Page 1 of/)).toBeTruthy();
  });

  it("marks Auto-translate (menu and confirmation) as needing a publish (SPEC19 H1)", async () => {
    const user = userEvent.setup();
    renderWithProviders(<KeyDetails />, { route });
    const trigger = screen
      .getAllByRole("button")
      .find((b) => b.querySelector(".lucide-ellipsis-vertical"))!;
    await user.click(trigger);
    const item = await screen.findByRole("menuitemradio", { name: "Auto-translate" });
    expect(within(item).getByText("Needs publish")).toBeInTheDocument();
    await user.click(item);
    expect(within(await screen.findByRole("dialog")).getByText("Needs publish")).toHaveAttribute(
      "tabindex",
      "0",
    );
  });

  it("auto-translates the key successfully from the menu", async () => {
    const user = userEvent.setup();
    translateKeyAsync.mockResolvedValue({ isSuccess: true });
    renderWithProviders(<KeyDetails />, { route });
    // Open the ellipsis dropdown and pick Auto-translate.
    const trigger = screen
      .getAllByRole("button")
      .find((b) => b.querySelector(".lucide-ellipsis-vertical"))!;
    await user.click(trigger);
    await user.click(await screen.findByText("Auto-translate"));
    // The confirm dialog appears; click Yes.
    await user.click(await screen.findByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(translateKeyAsync).toHaveBeenCalledWith(
        expect.objectContaining({ keyId: "k1", defaultLanguage: "de-DE" }),
      ),
    );
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({
        description:
          "Key translation is in progress. Publish changes to update the language files.",
      }),
    );
  });

  it("toasts an error when auto-translate returns errors", async () => {
    const user = userEvent.setup();
    translateKeyAsync.mockResolvedValue({ isSuccess: false, errors: ["x"] });
    renderWithProviders(<KeyDetails />, { route });
    const trigger = screen
      .getAllByRole("button")
      .find((b) => b.querySelector(".lucide-ellipsis-vertical"))!;
    await user.click(trigger);
    await user.click(await screen.findByText("Auto-translate"));
    await user.click(await screen.findByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });

  it("handles a thrown error during auto-translate", async () => {
    const user = userEvent.setup();
    translateKeyAsync.mockRejectedValue(new Error("boom"));
    renderWithProviders(<KeyDetails />, { route });
    const trigger = screen
      .getAllByRole("button")
      .find((b) => b.querySelector(".lucide-ellipsis-vertical"))!;
    await user.click(trigger);
    await user.click(await screen.findByText("Auto-translate"));
    await user.click(await screen.findByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });

  it("opens the delete dialog from the details toolbar", async () => {
    const user = userEvent.setup();
    renderWithProviders(<KeyDetails />, { route });
    await user.click(screen.getByRole("button", { name: /Delete/ }));
    expect(await screen.findByText("DeleteKeyStub")).toBeTruthy();
  });

  describe("SPEC11: polls only after its own Auto-translate", () => {
    const confirmAutoTranslate = async (user: ReturnType<typeof userEvent.setup>) => {
      const trigger = screen
        .getAllByRole("button")
        .find((b) => b.querySelector(".lucide-ellipsis-vertical"))!;
      await user.click(trigger);
      await user.click(await screen.findByText("Auto-translate"));
      await user.click(await screen.findByRole("button", { name: "Yes" }));
    };
    const lastJobs = () => h.useTranslateKeyWithPolling.mock.lastCall?.[0];

    it("registers no job while idle (H4)", () => {
      renderWithProviders(<KeyDetails />, { route });
      expect(lastJobs()).toEqual([]);
      expect(h.fetchKeyTranslationBaseline).not.toHaveBeenCalled();
    });

    it("fetches the baseline before the request and polls once it is accepted (H5)", async () => {
      const user = userEvent.setup();
      const order: string[] = [];
      h.fetchKeyTranslationBaseline.mockImplementation(async () => {
        order.push("baseline");
        return { keyId: "k1", baselineLastUpdateDate: "2026-11-23T10:00:00Z" };
      });
      translateKeyAsync.mockImplementation(async () => {
        order.push("translate");
        return { isSuccess: true };
      });
      renderWithProviders(<KeyDetails />, { route });

      await confirmAutoTranslate(user);

      await waitFor(() =>
        expect(lastJobs()).toEqual([
          { keyId: "k1", baselineLastUpdateDate: "2026-11-23T10:00:00Z" },
        ]),
      );
      expect(order).toEqual(["baseline", "translate"]);
      expect(h.fetchKeyTranslationBaseline).toHaveBeenCalledWith(
        expect.anything(),
        "t1",
        "k1",
        "de-DE",
      );
    });

    it("sends the request but registers no job without a baseline (C20)", async () => {
      const user = userEvent.setup();
      h.fetchKeyTranslationBaseline.mockResolvedValue(null);
      translateKeyAsync.mockResolvedValue({ isSuccess: true });
      renderWithProviders(<KeyDetails />, { route });

      await confirmAutoTranslate(user);

      await waitFor(() => expect(translateKeyAsync).toHaveBeenCalled());
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          description:
            "Key translation is in progress. Publish changes to update the language files.",
        }),
      );
      expect(lastJobs()).toEqual([]);
    });

    it("registers no job when the request is refused (C11)", async () => {
      const user = userEvent.setup();
      translateKeyAsync.mockResolvedValue({ isSuccess: false, errors: ["x"] });
      renderWithProviders(<KeyDetails />, { route });

      await confirmAutoTranslate(user);

      await waitFor(() =>
        expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
      );
      expect(lastJobs()).toEqual([]);
    });

    it("clears the job and shows the info toast at the cap (C8)", async () => {
      const user = userEvent.setup();
      translateKeyAsync.mockResolvedValue({ isSuccess: true });
      renderWithProviders(<KeyDetails />, { route });
      await confirmAutoTranslate(user);
      await waitFor(() => expect(lastJobs()).toHaveLength(1));

      const onSettled = h.useTranslateKeyWithPolling.mock.lastCall![2];
      act(() => onSettled("k1", "timedOut"));

      await waitFor(() => expect(lastJobs()).toEqual([]));
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "info",
          title: "Processing Translation",
          description:
            "Translation is taking longer than expected. The new values will appear when it finishes.",
        }),
      );
    });
  });
});
