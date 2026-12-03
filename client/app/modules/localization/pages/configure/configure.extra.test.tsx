import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { toast } from "@/hooks/use-toast";
import { Configure } from "./configure";

const saveWebhookAsync = vi.fn();
const deleteAsync = vi.fn();
const setDefaultAsync = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/components/modals/new-language/new-language", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLanguages: vi.fn(),
  useGetWebhook: vi.fn(),
  useSaveWebhook: vi.fn(),
  useSetDefaultLanguage: vi.fn(),
  useDeleteLanguage: vi.fn(),
}));

const h = vi.mocked(hooks);

const setDefaults = () => {
  h.useGetLanguages.mockReturnValue({
    isLoading: false,
    data: [
      {
        itemId: "en",
        languageName: "English",
        languageCode: "en-US",
        isDefault: true,
      },
      {
        itemId: "de",
        languageName: "German",
        languageCode: "de-DE",
        isDefault: false,
      },
    ],
  } as never);
  h.useGetWebhook.mockReturnValue({ data: undefined } as never);
  h.useSaveWebhook.mockReturnValue({
    isPending: false,
    mutateAsync: saveWebhookAsync,
  } as never);
  h.useSetDefaultLanguage.mockReturnValue({
    isPending: false,
    mutateAsync: setDefaultAsync,
  } as never);
  h.useDeleteLanguage.mockReturnValue({
    isPending: false,
    mutateAsync: deleteAsync,
  } as never);
};

// Open the first row's action menu (the German, non-default row).
const openRowMenu = async (user: ReturnType<typeof userEvent.setup>) => {
  const triggers = screen.getAllByRole("button").filter((b) => b.className.includes("h-8 w-8 p-0"));
  await user.click(triggers[triggers.length - 1]);
};

describe("configure (extra coverage)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setDefaults();
  });

  it("makes a language default through the confirmation dialog", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockResolvedValue({ isSuccess: true });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    expect(await screen.findByText("Make default language")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(setDefaultAsync).toHaveBeenCalled());
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ description: "Make default successfully." }),
    );
  });

  it("toasts an error when make-default returns errors", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockResolvedValue({ isSuccess: false, errors: ["nope"] });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });

  it("handles a thrown error from make-default", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockRejectedValue(new Error("boom"));
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });

  it("marks Delete language (menu and confirmation) as needing a publish (SPEC19 H1)", async () => {
    const user = userEvent.setup();
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    const item = await screen.findByRole("menuitem", { name: "Delete language" });
    expect(within(item).getByText("Needs publish")).toBeInTheDocument();
    await user.click(item);
    expect(within(await screen.findByRole("dialog")).getByText("Needs publish")).toHaveAttribute(
      "tabindex",
      "0",
    );
  });

  it("shows no hint for Make default language (SPEC19 H13)", async () => {
    const user = userEvent.setup();
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    const item = await screen.findByRole("menuitem", { name: "Make default language" });
    expect(within(item).queryByText("Needs publish")).toBeNull();
    await user.click(item);
    expect(within(await screen.findByRole("dialog")).queryByText("Needs publish")).toBeNull();
  });

  it("deletes a language successfully", async () => {
    const user = userEvent.setup();
    deleteAsync.mockResolvedValue({ isSuccess: true });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(deleteAsync).toHaveBeenCalled());
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ description: "Language deleted successfully. Publish changes to update the language files." }),
    );
  });

  it("surfaces an array error message on delete", async () => {
    const user = userEvent.setup();
    deleteAsync.mockResolvedValue({ isSuccess: false, errors: ["a", "b"] });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "destructive", description: "a, b" }),
      ),
    );
  });

  it("surfaces string values from an object error on delete", async () => {
    const user = userEvent.setup();
    deleteAsync.mockResolvedValue({
      isSuccess: false,
      errors: { first: "too many", second: "in use" },
    });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: "too many, in use",
        }),
      ),
    );
  });

  it("stringifies a non-string object error on delete", async () => {
    const user = userEvent.setup();
    deleteAsync.mockResolvedValue({
      isSuccess: false,
      errors: { count: 3 },
    });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: JSON.stringify({ count: 3 }),
        }),
      ),
    );
  });

  it("handles a thrown error message on delete", async () => {
    const user = userEvent.setup();
    deleteAsync.mockRejectedValue(new Error("delete failed"));
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: "delete failed",
        }),
      ),
    );
  });

  // The API client throws an HttpError on a 4xx: its message is the raw JSON of `errors`, and the
  // server's text is in `errors` (SPEC2: the default language cannot be deleted).
  const httpError = (errors: Record<string, string | string[]>) =>
    Object.assign(new Error(JSON.stringify(errors)), { status: 400, errors });

  it("shows the server's message, not raw JSON, when delete is refused with a 400", async () => {
    const user = userEvent.setup();
    deleteAsync.mockRejectedValue(
      httpError({ languageName: "The default language cannot be deleted. Set another language as default first." }),
    );
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete language"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: "The default language cannot be deleted. Set another language as default first.",
        }),
      ),
    );
  });

  it("shows the server's message when make-default is refused with a 400", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockRejectedValue(
      httpError({ languageName: ["The default language was changed at the same time. Reload and try again."] }),
    );
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: "The default language was changed at the same time. Reload and try again.",
        }),
      ),
    );
  });

  it("shows readable make-default errors from an unsuccessful response", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockResolvedValue({ isSuccess: false, errors: { languageName: "language not found" } });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "destructive", description: "language not found" }),
      ),
    );
  });

  it("never shows raw JSON when make-default returns nothing readable", async () => {
    const user = userEvent.setup();
    setDefaultAsync.mockResolvedValue({ isSuccess: false, errors: null });
    renderWithProviders(<Configure />);
    await openRowMenu(user);
    await user.click(await screen.findByText("Make default language"));
    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "destructive", description: expect.not.stringMatching(/^[{[]|null/) }),
      ),
    );
  });

  it("handles a thrown error from the webhook save", async () => {
    saveWebhookAsync.mockRejectedValue(new Error("network"));
    const { container } = renderWithProviders(<Configure />);
    fireEvent.change(screen.getByPlaceholderText("https://example.com/webhook"), {
      target: { value: "https://hooks.example.com/x" },
    });
    fireEvent.change(screen.getByPlaceholderText("application/json"), {
      target: { value: "application/json" },
    });
    fireEvent.change(screen.getByPlaceholderText("X-Webhook-Secret"), {
      target: { value: "X-Key" },
    });
    fireEvent.change(screen.getByPlaceholderText("********"), {
      target: { value: "s3cret" },
    });
    fireEvent.submit(container.querySelector("form")!);
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });
});
