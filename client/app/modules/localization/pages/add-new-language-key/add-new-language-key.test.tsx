import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { toast } from "@/hooks/use-toast";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { AddNewLanguageKey } from "./add-new-language-key";

const navigate = vi.fn();
const saveKeyAsync = vi.fn();

vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useNavigate: () => navigate,
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));
vi.mock("@/modules/localization/components/modals/new-module/new-module", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLanguageModules: vi.fn(),
  useGetLanguages: vi.fn(),
  useGetTranslationSuggestion: vi.fn(),
  useSaveBlocksLanguageKey: vi.fn(),
}));

const h = vi.mocked(hooks);

describe("language-module/add-new-language-key", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.useGetLanguageModules.mockReturnValue({
      data: [{ itemId: "m1", moduleName: "UILM" }],
    } as never);
    h.useGetLanguages.mockReturnValue({
      data: [
        { languageCode: "en-US", languageName: "English", isDefault: true },
        { languageCode: "de-DE", languageName: "German", isDefault: false },
      ],
    } as never);
    h.useGetTranslationSuggestion.mockReturnValue({ mutateAsync: vi.fn() } as never);
    h.useSaveBlocksLanguageKey.mockReturnValue({
      isPending: false,
      mutateAsync: saveKeyAsync,
    } as never);
  });

  it("shows the 'Needs publish' hint next to Save (SPEC19 H1)", () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    expect(screen.getByText("Needs publish")).toHaveAttribute("tabindex", "0");
  });

  it("should render the create-key form", () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    expect(screen.getByText("Create new key")).toBeTruthy();
    expect(screen.getByText("About the key")).toBeTruthy();
    expect(screen.getByPlaceholderText("Enter key name")).toBeTruthy();
  });

  it("should render Translations and Routes sections", async () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    // "Translations" is also the breadcrumb link; the card title is the heading.
    const title = await screen.findByRole("heading", { name: "Translations" });
    expect(within(title.closest("div.rounded-sm") as HTMLElement).getByText("Translations")).toBeTruthy();
    expect(screen.getByText("Routes")).toBeTruthy();
  });

  it("should accept typing a key name", () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    const input = screen.getByPlaceholderText("Enter key name") as HTMLInputElement;
    fireEvent.change(input, { target: { value: "greeting" } });
    expect(input.value).toBe("greeting");
  });

  it("should add a route field", () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    const before = screen.queryAllByPlaceholderText("Enter route").length;
    fireEvent.click(screen.getByRole("button", { name: /Add Route/ }));
    expect(screen.queryAllByPlaceholderText("Enter route").length).toBe(before + 1);
  });

  it("should not validate the new-key form when opening the new-module flow", () => {
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });
    const moduleCombobox = screen.getByRole("combobox");

    expect(moduleCombobox.getAttribute("type")).toBe("button");
    fireEvent.click(moduleCombobox);
    fireEvent.click(screen.getByRole("button", { name: "New Module" }));

    expect(screen.queryByText("Key name is required")).toBeNull();
    expect(screen.queryByText("Module is required")).toBeNull();
    expect(screen.queryByText("Default value is required")).toBeNull();
  });

  it("should submit a valid new key", async () => {
    saveKeyAsync.mockResolvedValue({ success: true });
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });

    fireEvent.change(screen.getByPlaceholderText("Enter key name"), {
      target: { value: "greeting" },
    });
    // Select a module via the combobox popover.
    fireEvent.click(screen.getByRole("combobox"));
    fireEvent.click(screen.getByRole("option", { name: /UILM/ }));
    // Provide the required default value.
    fireEvent.change(screen.getByPlaceholderText("Enter default value"), {
      target: { value: "Hello" },
    });

    fireEvent.submit(screen.getByPlaceholderText("Enter key name").closest("form")!);

    await waitFor(() => expect(saveKeyAsync).toHaveBeenCalled());
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ description: "Language key added. Publish changes to update the language files." }),
    );
    expect(navigate).toHaveBeenCalledWith("/scoped/services/language", {
      replace: true,
    });
  });
});

describe("language-module/add-new-language-key text direction (SPEC13 issue 28)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.useGetLanguageModules.mockReturnValue({
      data: [{ itemId: "m1", moduleName: "UILM" }],
    } as never);
    h.useGetTranslationSuggestion.mockReturnValue({ mutateAsync: vi.fn() } as never);
    h.useSaveBlocksLanguageKey.mockReturnValue({
      isPending: false,
      mutateAsync: saveKeyAsync,
    } as never);
  });

  const renderPage = () =>
    renderWithProviders(<AddNewLanguageKey />, {
      route: "/app/abc/services/language/translations/new-key",
    });

  it("renders the default value and each translation in its language's direction (H10)", () => {
    h.useGetLanguages.mockReturnValue({
      data: [
        { languageCode: "en-US", languageName: "English", isDefault: true },
        { languageCode: "ar-SA", languageName: "Arabic", isDefault: false },
        { languageCode: "de-DE", languageName: "German", isDefault: false },
      ],
    } as never);
    renderPage();

    expect(document.getElementById("defaultValue")).toHaveAttribute("dir", "ltr");
    // Each translation row holds its language label and its textarea.
    const rowTextarea = (labelText: string) =>
      within(
        screen.getByText(labelText).closest("div.grid.gap-3") as HTMLElement,
      ).getByPlaceholderText("Enter translation");
    expect(rowTextarea("Arabic Translation")).toHaveAttribute("dir", "rtl");
    expect(rowTextarea("German Translation")).toHaveAttribute("dir", "ltr");
  });

  it("renders an rtl default language's value as rtl", () => {
    h.useGetLanguages.mockReturnValue({
      data: [
        { languageCode: "he-IL", languageName: "Hebrew", isDefault: true },
        { languageCode: "en-US", languageName: "English", isDefault: false },
      ],
    } as never);
    renderPage();

    expect(document.getElementById("defaultValue")).toHaveAttribute("dir", "rtl");
  });
});
