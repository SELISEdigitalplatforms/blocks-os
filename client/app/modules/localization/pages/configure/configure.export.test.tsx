import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { localizationTransferApi } from "@/modules/localization/components/localization-transfer/localization-transfer-actions";
import { Configure } from "./configure";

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

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

describe("language-module/configure export selection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.useGetWebhook.mockReturnValue({ data: undefined } as never);
    h.useSaveWebhook.mockReturnValue({ isPending: false, mutateAsync: vi.fn() } as never);
    h.useSetDefaultLanguage.mockReturnValue({ mutateAsync: vi.fn() } as never);
    h.useDeleteLanguage.mockReturnValue({ isPending: false, mutateAsync: vi.fn() } as never);
    h.useGetLanguages.mockReturnValue({
      isLoading: false,
      data: [
        { itemId: "l-en", languageName: "English", languageCode: "en-US", isDefault: true },
        { itemId: "l-de", languageName: "German", languageCode: "de-DE", isDefault: false },
      ],
    } as never);
  });

  it("exports all when nothing is ticked", async () => {
    const start = vi
      .spyOn(localizationTransferApi, "startExport")
      .mockResolvedValue({ jobId: "e1" } as never);
    const user = userEvent.setup();
    renderWithProviders(<Configure />);

    expect(exportButton().getAttribute("aria-label")).toBe("Export all");
    await user.click(exportButton());
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({}));
  });

  it("exports the ticked languages and clears the selection", async () => {
    const start = vi
      .spyOn(localizationTransferApi, "startExport")
      .mockResolvedValue({ jobId: "e1" } as never);
    const user = userEvent.setup();
    renderWithProviders(<Configure />);

    await user.click(screen.getByRole("checkbox", { name: "Select German" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    await user.click(screen.getByRole("checkbox", { name: "Select all languages on this page" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");

    await user.click(exportButton());
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["l-de", "l-en"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
    expect(
      screen.getByRole("checkbox", { name: "Select German" }).getAttribute("aria-checked"),
    ).toBe("false");
  });

  it("unticks every shown language from the header checkbox", async () => {
    const user = userEvent.setup();
    renderWithProviders(<Configure />);

    const all = () => screen.getByRole("checkbox", { name: "Select all languages on this page" });
    await user.click(all());
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");
    await user.click(all());
    expect(exportButton().getAttribute("aria-label")).toBe("Export all");
  });
});
