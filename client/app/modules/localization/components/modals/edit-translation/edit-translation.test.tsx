import "@/modules/localization/i18n";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  useGetTranslationSuggestion,
  useSaveBlocksLanguageKey,
} from "@/modules/localization/hooks/use-language-manager";
import { toast } from "@/hooks/use-toast";
import { IBlocksLanguageKey, ILanguageConfig } from "@/modules/localization/models/language";
import EditTranslation from "./edit-translation";

const saveKeyAsync = vi.fn();
const autoTranslateAsync = vi.fn();

vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useSaveBlocksLanguageKey: vi.fn(() => ({
    isPending: false,
    mutateAsync: saveKeyAsync,
  })),
  useGetTranslationSuggestion: vi.fn(() => ({
    isPending: false,
    mutateAsync: autoTranslateAsync,
  })),
}));
vi.mock("@/modules/localization/hooks/use-glossary-match", () => ({
  MATCH_DEBOUNCE_MS: 300,
  useGlossaryMatch: () => ({ matches: [], isLoading: false, isError: false }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));

const keyDetails: IBlocksLanguageKey = {
  itemId: "key-1",
  keyName: "greeting",
  moduleId: "module-1",
  routes: [],
  glossaryIds: [],
  resources: [
    { culture: "en-US", value: "Hello" },
    { culture: "de-DE", value: "Hallo" },
  ],
  isPartiallyTranslated: false,
  lastUpdateDate: "",
  createDate: "",
  context: "",
};

const languageListData: ILanguageConfig[] = [
  { itemId: "l1", languageName: "English", languageCode: "en-US", isDefault: true },
  { itemId: "l2", languageName: "German", languageCode: "de-DE" },
];

const withDialog = (node: React.ReactNode, onOpenChange: (open: boolean) => void = () => {}) => (
  <Dialog open onOpenChange={onOpenChange}>
    {node}
  </Dialog>
);

describe("components/modals/edit-translation", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useSaveBlocksLanguageKey).mockReturnValue({
      isPending: false,
      mutateAsync: saveKeyAsync,
    } as never);
    vi.mocked(useGetTranslationSuggestion).mockReturnValue({
      isPending: false,
      mutateAsync: autoTranslateAsync,
    } as never);
  });

  it("shows the 'Needs publish' hint in the footer and the reminder in the success toast (SPEC19 H1, H3)", async () => {
    saveKeyAsync.mockResolvedValue({ success: true });
    render(
      withDialog(
        <EditTranslation
          dialogTitle="Edit"
          keyDetails={keyDetails}
          destinationLanguageCode="de-DE"
          languageListData={languageListData}
          onClose={vi.fn()}
        />,
      ),
    );
    expect(screen.getByText("Needs publish")).toHaveAttribute("tabindex", "0");
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Save" }));
    });
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({
        variant: "success",
        description: expect.stringMatching(/Publish changes to update the language files\.$/),
      }),
    );
  });

  describe("H1 — Success closes dialog", () => {
    it("shows a success toast and closes the dialog", async () => {
      saveKeyAsync.mockResolvedValue({ success: true });
      const onClose = vi.fn();
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={keyDetails}
            destinationLanguageCode="de-DE"
            languageListData={languageListData}
            onClose={onClose}
          />,
        ),
      );

      const saveBtn = screen.getByRole("button", { name: "Save" });
      await act(async () => {
        fireEvent.click(saveBtn);
      });

      expect(saveKeyAsync).toHaveBeenCalledWith(
        expect.objectContaining({ itemId: "key-1", keyName: "greeting" }),
      );
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "success", title: "Success" }),
      );
      expect(onClose).toHaveBeenCalledWith(false);
    });
  });

  describe("H3 — Failure keeps dialog open", () => {
    it("shows an error toast and does not close the dialog", async () => {
      saveKeyAsync.mockResolvedValue({ success: false, errorMessage: "Validation failed" });
      const onClose = vi.fn();
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={keyDetails}
            destinationLanguageCode="de-DE"
            languageListData={languageListData}
            onClose={onClose}
          />,
        ),
      );

      const saveBtn = screen.getByRole("button", { name: "Save" });
      await act(async () => {
        fireEvent.click(saveBtn);
      });

      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          title: "Error",
          description: "Validation failed",
        }),
      );
      expect(onClose).not.toHaveBeenCalled();
    });
  });

  describe("C3 — Exception keeps dialog open", () => {
    it("shows an error toast on a thrown exception and does not close the dialog", async () => {
      saveKeyAsync.mockRejectedValue(new Error("Network timeout"));
      const onClose = vi.fn();
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={keyDetails}
            destinationLanguageCode="de-DE"
            languageListData={languageListData}
            onClose={onClose}
          />,
        ),
      );

      const saveBtn = screen.getByRole("button", { name: "Save" });
      await act(async () => {
        fireEvent.click(saveBtn);
      });

      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          title: "Error",
          description: "Network timeout",
        }),
      );
      expect(onClose).not.toHaveBeenCalled();
    });
  });

  describe("C5 — Cancel closes without calling the API", () => {
    it("does not call the save API when Cancel is clicked", async () => {
      const onClose = vi.fn();
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={keyDetails}
            destinationLanguageCode="de-DE"
            languageListData={languageListData}
            onClose={onClose}
          />,
        ),
      );

      const cancelBtn = screen.getByRole("button", { name: "Cancel" });
      await act(async () => {
        fireEvent.click(cancelBtn);
      });

      expect(saveKeyAsync).not.toHaveBeenCalled();
    });
  });

  describe("H5 — Save button re-enabled once the pending mutation resolves", () => {
    it("is not disabled once isPending returns to false after a resolved save", async () => {
      saveKeyAsync.mockResolvedValue({ success: true });
      vi.mocked(useSaveBlocksLanguageKey).mockReturnValue({
        isPending: false,
        mutateAsync: saveKeyAsync,
      } as never);
      const onClose = vi.fn();
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={keyDetails}
            destinationLanguageCode="de-DE"
            languageListData={languageListData}
            onClose={onClose}
          />,
        ),
      );

      const saveBtn = screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
      await act(async () => {
        fireEvent.click(saveBtn);
      });

      expect(onClose).toHaveBeenCalledWith(false);
      expect(saveBtn.disabled).toBe(false);
    });
  });

  describe("SPEC11 issue 22 — the cached key is never written", () => {
    const languagesWithFrench: ILanguageConfig[] = [
      ...languageListData,
      { itemId: "l3", languageName: "French", languageCode: "fr-FR" },
    ];
    const freshKey = (): IBlocksLanguageKey => structuredClone(keyDetails);

    const renderEdit = (key: IBlocksLanguageKey, culture: string) =>
      render(
        withDialog(
          <EditTranslation
            dialogTitle="Edit"
            keyDetails={key}
            destinationLanguageCode={culture}
            languageListData={languagesWithFrench}
            onClose={vi.fn()}
          />,
        ),
      );

    const typeAndSave = async (value: string) => {
      fireEvent.change(screen.getByRole("textbox"), { target: { value } });
      await act(async () => {
        fireEvent.click(screen.getByRole("button", { name: "Save" }));
      });
    };

    const sentResources = (call = 0) =>
      (saveKeyAsync.mock.calls[call][0] as { resources: IBlocksLanguageKey["resources"] })
        .resources;

    it("H1: replaces only the edited culture in a new array, in the original order", async () => {
      saveKeyAsync.mockResolvedValue({ success: true });
      const key = freshKey();
      const before = structuredClone(key);
      renderEdit(key, "de-DE");

      await typeAndSave("Servus");

      expect(sentResources()).toEqual([
        { culture: "en-US", value: "Hello" },
        { culture: "de-DE", value: "Servus" },
      ]);
      expect(sentResources()).not.toBe(key.resources);
      expect(key).toEqual(before);
    });

    it("H2: appends exactly one entry for a culture the key does not have", async () => {
      saveKeyAsync.mockResolvedValue({ success: true });
      const key = freshKey();
      const before = structuredClone(key);
      renderEdit(key, "fr-FR");

      await typeAndSave("Bonjour");

      expect(sentResources()).toEqual([
        { culture: "en-US", value: "Hello" },
        { culture: "de-DE", value: "Hallo" },
        { culture: "fr-FR", value: "Bonjour" },
      ]);
      expect(key).toEqual(before);
    });

    it("C1: a refused save leaves the key unchanged and keeps the typed text", async () => {
      saveKeyAsync.mockResolvedValue({ success: false, errorMessage: "X" });
      const key = freshKey();
      const resourcesRef = key.resources;
      const before = structuredClone(key);
      renderEdit(key, "de-DE");

      await typeAndSave("Servus");

      expect(key).toEqual(before);
      expect(key.resources).toBe(resourcesRef);
      expect(screen.getByRole("textbox")).toHaveValue("Servus");
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "destructive", description: "X" }),
      );
    });

    it("C2: a thrown save leaves the key unchanged", async () => {
      saveKeyAsync.mockRejectedValue(new Error("Network timeout"));
      const key = freshKey();
      const before = structuredClone(key);
      renderEdit(key, "de-DE");

      await typeAndSave("Servus");

      expect(key).toEqual(before);
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" }));
    });

    it("C3: a later save of another language sends the stored value, not the failed text", async () => {
      const key = freshKey();
      saveKeyAsync.mockResolvedValueOnce({ success: false, errorMessage: "X" });
      const first = renderEdit(key, "de-DE");
      await typeAndSave("Servus");
      first.unmount();

      saveKeyAsync.mockResolvedValueOnce({ success: true });
      renderEdit(key, "fr-FR");
      await typeAndSave("Bonjour");

      expect(sentResources(1)).toEqual([
        { culture: "en-US", value: "Hello" },
        { culture: "de-DE", value: "Hallo" },
        { culture: "fr-FR", value: "Bonjour" },
      ]);
    });

    it("C4: a key with no resources array sends one entry without assigning to the key", async () => {
      saveKeyAsync.mockResolvedValue({ success: true });
      const key = { ...freshKey(), resources: undefined } as unknown as IBlocksLanguageKey;
      renderEdit(key, "de-DE");

      await typeAndSave("Hallo");

      expect(sentResources()).toEqual([{ culture: "de-DE", value: "Hallo" }]);
      expect(key.resources).toBeUndefined();
    });
  });
});

describe("components/modals/edit-translation text direction (SPEC13 issue 28)", () => {
  const rtlLanguages: ILanguageConfig[] = [
    ...languageListData,
    { itemId: "l3", languageName: "Arabic", languageCode: "ar-SA" },
  ];
  const rtlKey: IBlocksLanguageKey = {
    ...keyDetails,
    resources: [...keyDetails.resources, { culture: "ar-SA", value: "مرحبا" }],
  };

  const renderFor = (destinationLanguageCode: string) =>
    render(
      withDialog(
        <EditTranslation
          dialogTitle="Edit"
          keyDetails={rtlKey}
          destinationLanguageCode={destinationLanguageCode}
          languageListData={rtlLanguages}
          onClose={vi.fn()}
        />,
      ),
    );

  const sourceBox = () => screen.getByText("Hello").closest("[dir]") as HTMLElement;

  it("renders an rtl target with an ltr source aligned to the start edge (H7, H14)", () => {
    renderFor("ar-SA");
    expect(document.getElementById("destinationLanguageText")).toHaveAttribute("dir", "rtl");
    expect(sourceBox()).toHaveAttribute("dir", "ltr");
    expect(sourceBox()).toHaveClass("text-start");
    expect(sourceBox()).not.toHaveClass("text-left");
  });

  it("keeps an ltr target ltr (C9)", () => {
    renderFor("de-DE");
    expect(document.getElementById("destinationLanguageText")).toHaveAttribute("dir", "ltr");
    expect(sourceBox()).toHaveAttribute("dir", "ltr");
  });

  it("uses the default language's direction for the source box", () => {
    const arabicDefault: ILanguageConfig[] = [
      { itemId: "l3", languageName: "Arabic", languageCode: "ar-SA", isDefault: true },
      { itemId: "l1", languageName: "English", languageCode: "en-US" },
    ];
    render(
      withDialog(
        <EditTranslation
          dialogTitle="Edit"
          keyDetails={rtlKey}
          destinationLanguageCode="en-US"
          languageListData={arabicDefault}
          onClose={vi.fn()}
        />,
      ),
    );
    expect(screen.getByText("مرحبا").closest("[dir]")).toHaveAttribute("dir", "rtl");
    expect(document.getElementById("destinationLanguageText")).toHaveAttribute("dir", "ltr");
  });
});
