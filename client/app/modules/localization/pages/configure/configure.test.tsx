import { fireEvent, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { toast } from "@/hooks/use-toast";
import { Configure } from "./configure";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const saveWebhookAsync = vi.fn();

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
  useGetAiModels: vi.fn(),
  useGetAiSettings: vi.fn(),
  useSaveAiSettings: vi.fn(),
}));

const h = vi.mocked(hooks);

const setDefaults = () => {
  h.useGetWebhook.mockReturnValue({ data: undefined } as never);
  h.useSaveWebhook.mockReturnValue({
    isPending: false,
    mutateAsync: saveWebhookAsync,
  } as never);
  h.useSetDefaultLanguage.mockReturnValue({ mutateAsync: vi.fn() } as never);
  h.useDeleteLanguage.mockReturnValue({
    isPending: false,
    mutateAsync: vi.fn(),
  } as never);
};

describe("language-module/configure", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setDefaults();
  });

  it("should show a loading skeleton while languages load", () => {
    h.useGetLanguages.mockReturnValue({
      isLoading: true,
      data: undefined,
    } as never);
    const { container } = renderWithProviders(<Configure />);
    expect(container.querySelectorAll(".animate-pulse").length).toBeGreaterThan(0);
  });

  it("should render the languages table and webhook form", () => {
    h.useGetLanguages.mockReturnValue({
      isLoading: false,
      data: [
        { itemId: "en", languageName: "English", languageCode: "en-US", isDefault: true },
        { itemId: "de", languageName: "German", languageCode: "de-DE", isDefault: false },
      ],
    } as never);
    renderWithProviders(<Configure />);
    expect(screen.getByText("Configure Languages")).toBeTruthy();
    expect(screen.getByText("Languages")).toBeTruthy();
    expect(screen.getByText("Webhooks")).toBeTruthy();
    expect(screen.getByText("English")).toBeTruthy();
    expect(screen.getByText("German")).toBeTruthy();
    const languageRow = screen.getByText("English").closest("tr");
    expect(languageRow?.className).not.toContain("cursor-pointer");
    expect(languageRow?.className).not.toContain("hover:bg-muted/50");
  });

  it("should disable Save Webhook until the form values change", async () => {
    h.useGetLanguages.mockReturnValue({ isLoading: false, data: [] } as never);
    h.useGetWebhook.mockReturnValue({
      data: {
        url: "https://saved.example.com/webhook",
        contentType: "application/json",
        blocksWebhookSecret: { headerKey: "X-Saved", secret: "saved-secret" },
        isDisabled: false,
      },
    } as never);
    renderWithProviders(<Configure />);

    const saveButton = screen.getByRole("button", { name: "Save Webhook" }) as HTMLButtonElement;
    await waitFor(() => expect(saveButton.disabled).toBe(true));

    const urlInput = screen.getByPlaceholderText("https://example.com/webhook");
    fireEvent.change(urlInput, { target: { value: "https://changed.example.com/webhook" } });
    expect(saveButton.disabled).toBe(false);

    fireEvent.change(urlInput, { target: { value: "https://saved.example.com/webhook" } });
    expect(saveButton.disabled).toBe(true);
  });

  it.each([
    "h://",
    "https://e",
    "htp://example.com",
    "https://example..com",
    "https://example.com:",
    "example.com/webhook",
    "ftp://example.com/webhook",
    "https:example.com/webhook",
  ])("should reject the invalid webhook URL %s with an inline error", async (invalidUrl) => {
    h.useGetLanguages.mockReturnValue({ isLoading: false, data: [] } as never);
    h.useGetWebhook.mockReturnValue({
      data: {
        url: "https://saved.example.com/webhook",
        contentType: "application/json",
        blocksWebhookSecret: { headerKey: "X-Saved", secret: "saved-secret" },
        isDisabled: false,
      },
    } as never);
    renderWithProviders(<Configure />);

    fireEvent.change(screen.getByPlaceholderText("https://example.com/webhook"), {
      target: { value: invalidUrl },
    });
    fireEvent.click(screen.getByRole("button", { name: "Save Webhook" }));

    expect(
      await screen.findByText("Enter a valid URL starting with http:// or https://"),
    ).toBeTruthy();
    expect(saveWebhookAsync).not.toHaveBeenCalled();
  });

  it("should submit the webhook form", async () => {
    saveWebhookAsync.mockResolvedValue({ success: true });
    h.useGetLanguages.mockReturnValue({
      isLoading: false,
      data: [{ itemId: "en", languageName: "English", languageCode: "en-US", isDefault: true }],
    } as never);
    const { container } = renderWithProviders(<Configure />);
    fireEvent.change(screen.getByPlaceholderText("https://example.com/webhook"), {
      target: { value: "  https://hooks.example.com/x  " },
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
      expect(saveWebhookAsync).toHaveBeenCalledWith(
        expect.objectContaining({ url: "https://hooks.example.com/x" }),
      ),
    );
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ description: "Webhook saved successfully." }),
    );
    expect(
      (screen.getByRole("button", { name: "Save Webhook" }) as HTMLButtonElement).disabled,
    ).toBe(true);
  });

  it("should toast an error when the webhook save fails", async () => {
    saveWebhookAsync.mockResolvedValue({ success: false, errorMessage: "bad" });
    h.useGetLanguages.mockReturnValue({
      isLoading: false,
      data: [{ itemId: "en", languageName: "English", languageCode: "en-US", isDefault: true }],
    } as never);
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

  it("should prefill the webhook form from existing config", () => {
    h.useGetLanguages.mockReturnValue({
      isLoading: false,
      data: [{ itemId: "en", languageName: "English", languageCode: "en-US", isDefault: true }],
    } as never);
    h.useGetWebhook.mockReturnValue({
      data: {
        url: "https://saved.example.com",
        contentType: "application/json",
        blocksWebhookSecret: { headerKey: "X-Saved", secret: "sv" },
        isDisabled: false,
      },
    } as never);
    renderWithProviders(<Configure />);
    expect(
      (screen.getByPlaceholderText("https://example.com/webhook") as HTMLInputElement).value,
    ).toBe("https://saved.example.com");
  });

  describe("AI translation card (#375)", () => {
    type BlocksWindow = Window & { __BLOCKS_ENV__?: Record<string, string | undefined> };

    beforeEach(() => {
      h.useGetLanguages.mockReturnValue({ isLoading: false, data: [] } as never);
      h.useGetAiModels.mockReturnValue({ data: [], isLoading: false, error: null } as never);
      h.useGetAiSettings.mockReturnValue({
        data: {
          modelId: null,
          isAllowed: true,
          defaultModelId: null,
          updatedBy: null,
          updatedDate: null,
        },
        isLoading: false,
        error: null,
      } as never);
      h.useSaveAiSettings.mockReturnValue({ mutateAsync: vi.fn(), isPending: false } as never);
    });

    afterEach(() => {
      delete (window as BlocksWindow).__BLOCKS_ENV__;
    });

    it("C3, C15: is not shown and its hooks are not called while the flag is off", () => {
      renderWithProviders(<Configure />);

      expect(screen.getByText("Webhooks")).toBeTruthy();
      expect(screen.queryByText("AI translation")).toBeNull();
      expect(h.useGetAiModels).not.toHaveBeenCalled();
      expect(h.useGetAiSettings).not.toHaveBeenCalled();
    });

    it("H7: is shown after the Webhooks card while the flag is on", () => {
      (window as BlocksWindow).__BLOCKS_ENV__ = { BLOCKS_LOCALIZATION_AI_MODEL_SELECTION: "true" };
      renderWithProviders(<Configure />);

      const webhooks = screen.getByText("Webhooks");
      const ai = screen.getByText("AI translation");
      expect(webhooks.compareDocumentPosition(ai) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    });
  });
});

describe("Configure access (SPEC37 H13)", () => {
  it("view only: no New Language and no Save Webhook", () => {
    h.useGetLanguages.mockReturnValue({ isLoading: false, data: [] } as never);
    renderWithProviders(
      <WithGrants grants={["language::view"]}>
        <Configure />
      </WithGrants>,
    );
    expect(screen.queryByRole("button", { name: /New Language/ })).toBeNull();
    expect(screen.queryByRole("button", { name: "Save Webhook" })).toBeNull();
  });

  it("language::edit brings them", () => {
    h.useGetLanguages.mockReturnValue({ isLoading: false, data: [] } as never);
    renderWithProviders(
      <WithGrants grants={["language::view", "language::edit"]}>
        <Configure />
      </WithGrants>,
    );
    expect(screen.getByRole("button", { name: /New Language/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Save Webhook" })).toBeTruthy();
  });
});
