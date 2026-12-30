import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { toast } from "@/hooks/use-toast";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { FORBIDDEN_ERROR_MESSAGE } from "@/modules/localization/lib/error";
import { renderWithProviders } from "@/modules/localization/test-utils/render";
import tools from "@/modules/localization/i18n/localization.tools.en.json";
import { AiTranslationCard } from "./ai-translation-card";

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetAiModels: vi.fn(),
  useGetAiSettings: vi.fn(),
  useSaveAiSettings: vi.fn(),
}));

type BlocksWindow = Window & { __BLOCKS_ENV__?: Record<string, string | undefined> };

const h = vi.mocked(hooks);
const saveAsync = vi.fn();

const MINI = { id: "m1", name: "GPT-4o Mini", isDefault: true };
const LARGE = { id: "m2", name: "GPT-4.1", isDefault: false };

const settings = (overrides: Partial<Record<string, unknown>> = {}) => ({
  modelId: null,
  isAllowed: true,
  defaultModelId: "m1",
  updatedBy: null,
  updatedDate: null,
  ...overrides,
});

const setFlag = (value: string | undefined) => {
  (window as BlocksWindow).__BLOCKS_ENV__ = { BLOCKS_LOCALIZATION_AI_MODEL_SELECTION: value };
};

const ready = ({
  models = [MINI, LARGE],
  saved = settings(),
}: { models?: unknown[]; saved?: unknown } = {}) => {
  h.useGetAiModels.mockReturnValue({ data: models, isLoading: false, error: null } as never);
  h.useGetAiSettings.mockReturnValue({ data: saved, isLoading: false, error: null } as never);
};

const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
const modelSelect = () => screen.getByRole("combobox", { name: "Model" });

const chooseModel = async (user: ReturnType<typeof userEvent.setup>, name: string) => {
  await user.click(modelSelect());
  await user.click(await screen.findByRole("option", { name }));
};

describe("AiTranslationCard (#375)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setFlag("true");
    h.useSaveAiSettings.mockReturnValue({ mutateAsync: saveAsync, isPending: false } as never);
    saveAsync.mockResolvedValue({ isSuccess: true });
    ready();
  });

  afterEach(() => {
    delete (window as BlocksWindow).__BLOCKS_ENV__;
  });

  it.each([["false"], [""], ["__BLOCKS_LOCALIZATION_AI_MODEL_SELECTION__"], ["TRUE"], [undefined]])(
    "C3: renders nothing and requests nothing while the flag is %s",
    (value) => {
      setFlag(value);
      const { container } = renderWithProviders(<AiTranslationCard />);

      expect(container.innerHTML).toBe("");
      expect(h.useGetAiModels).not.toHaveBeenCalled();
      expect(h.useGetAiSettings).not.toHaveBeenCalled();
      expect(h.useSaveAiSettings).not.toHaveBeenCalled();
    },
  );

  it("shows skeletons in place of the field while loading", () => {
    h.useGetAiModels.mockReturnValue({ data: undefined, isLoading: true, error: null } as never);
    renderWithProviders(<AiTranslationCard />);

    expect(screen.getByText("AI translation")).toBeTruthy();
    expect(screen.getByTestId("ai-model-loading")).toBeTruthy();
    expect(screen.queryByRole("combobox")).toBeNull();
    expect(saveButton().disabled).toBe(true);
  });

  it("H7, H10: shows the Default option and each allowed model by name, with the real ui-kit parts", async () => {
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    expect(screen.getByText("AI translation").className).toContain("font-semibold");
    expect(modelSelect().textContent).toBe("Default (GPT-4o Mini)");
    await user.click(modelSelect());
    const options = within(await screen.findByRole("listbox")).getAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual([
      "Default (GPT-4o Mini)",
      "GPT-4o Mini",
      "GPT-4.1",
    ]);
  });

  it("H7: selects the saved model and keeps Save disabled until the selection changes", async () => {
    ready({ saved: settings({ modelId: "m2" }) });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await waitFor(() => expect(modelSelect().textContent).toBe("GPT-4.1"));
    expect(saveButton().disabled).toBe(true);

    await chooseModel(user, "Default (GPT-4o Mini)");
    expect(saveButton().disabled).toBe(false);

    await chooseModel(user, "GPT-4.1");
    expect(saveButton().disabled).toBe(true);
  });

  it("H8: saves the chosen model, shows the success toast, and posts null for Default", async () => {
    const user = userEvent.setup();
    const { rerender } = renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    await user.click(saveButton());

    await waitFor(() => expect(saveAsync).toHaveBeenCalledWith({ modelId: "m2" }));
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({ variant: "success", description: "AI translation model saved." }),
    );

    // The refreshed settings now hold m2; going back to Default posts null.
    ready({ saved: settings({ modelId: "m2" }) });
    rerender(<AiTranslationCard />);
    await waitFor(() => expect(modelSelect().textContent).toBe("GPT-4.1"));
    await chooseModel(user, "Default (GPT-4o Mini)");
    await user.click(saveButton());
    await waitFor(() => expect(saveAsync).toHaveBeenLastCalledWith({ modelId: null }));
  });

  it("disables Save while the save is pending", async () => {
    h.useSaveAiSettings.mockReturnValue({ mutateAsync: saveAsync, isPending: true } as never);
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    expect(saveButton().disabled).toBe(true);
  });

  it("H12: warns when the saved model is no longer allowed and selects Default", async () => {
    ready({ saved: settings({ modelId: "m0", isAllowed: false }) });
    renderWithProviders(<AiTranslationCard />);

    const alert = screen.getByRole("alert");
    expect(alert.textContent).toContain(
      "The saved model is no longer allowed. The default model is used.",
    );
    await waitFor(() => expect(modelSelect().textContent).toBe("Default (GPT-4o Mini)"));
  });

  it("H12: a stored model that is no longer allowed can be cleared by saving Default", async () => {
    ready({ saved: settings({ modelId: "m0", isAllowed: false }) });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());
    await waitFor(() => expect(saveAsync).toHaveBeenCalledWith({ modelId: null }));
  });

  it("keeps Save disabled while the settings are read again after a save", async () => {
    h.useGetAiSettings.mockReturnValue({
      data: settings(),
      isLoading: false,
      isFetching: true,
      error: null,
    } as never);
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    expect(saveButton().disabled).toBe(true);
  });

  it("C12: offers only Default with the empty text when no model is listed (Ex 6)", async () => {
    ready({ models: [], saved: settings({ modelId: "m1" }) });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    expect(screen.getByText("No other AI models are available.")).toBeTruthy();
    expect(modelSelect().textContent).toBe("Default (m1)");
    await user.click(modelSelect());
    expect(within(await screen.findByRole("listbox")).getAllByRole("option")).toHaveLength(1);
  });

  it("C12: shows the load-failure banner and disables the select and Save when the models fail", () => {
    h.useGetAiModels.mockReturnValue({
      data: undefined,
      isLoading: false,
      error: { status: 500, errors: { Request: "The server is unavailable." } },
    } as never);
    renderWithProviders(<AiTranslationCard />);

    const alert = screen.getByRole("alert");
    expect(alert.textContent).toContain("AI models could not be loaded.");
    expect(alert.textContent).toContain("The server is unavailable.");
    expect((modelSelect() as HTMLButtonElement).disabled).toBe(true);
    expect(saveButton().disabled).toBe(true);
    expect(screen.queryByText("No other AI models are available.")).toBeNull();
  });

  it("C11: a 403 shows the shared no-permission text and keeps the selection", async () => {
    saveAsync.mockRejectedValue({ status: 403 });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    await user.click(saveButton());

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ variant: "destructive", description: FORBIDDEN_ERROR_MESSAGE }),
      ),
    );
    expect(modelSelect().textContent).toBe("GPT-4.1");
    expect(saveButton().disabled).toBe(false);
  });

  it("C11: a 400 shows the server's message", async () => {
    saveAsync.mockRejectedValue({ status: 400, errors: { ModelId: "This model is not allowed." } });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    await user.click(saveButton());

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "destructive",
          description: "This model is not allowed.",
        }),
      ),
    );
  });

  it("shows an error toast when the save answers without success", async () => {
    saveAsync.mockResolvedValue({
      isSuccess: false,
      errors: { ModelId: "This model is not allowed." },
    });
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await chooseModel(user, "GPT-4.1");
    await user.click(saveButton());

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(expect.objectContaining({ variant: "destructive" })),
    );
  });

  it("C14: the select works with the keyboard and Save is reached by Tab", async () => {
    const user = userEvent.setup();
    renderWithProviders(<AiTranslationCard />);

    await user.tab();
    expect(document.activeElement).toBe(modelSelect());
    await user.keyboard("{Enter}");
    await screen.findByRole("listbox");
    await user.keyboard("{ArrowDown}{ArrowDown}{Enter}");
    await waitFor(() => expect(screen.queryByRole("listbox")).toBeNull());
    expect(modelSelect().textContent).toBe("GPT-4.1");

    await user.tab();
    expect(document.activeElement).toBe(saveButton());
    expect(saveButton().className).toContain("focus-visible:ring");
  });

  it("H11: every text the card shows is an English localization.tools key", async () => {
    ready({ models: [], saved: settings({ modelId: "m0", isAllowed: false }) });
    renderWithProviders(<AiTranslationCard />);

    const english = new Set(Object.values(tools as Record<string, string>));
    expect(english).toContain("AI translation");
    for (const text of [
      "AI translation",
      "Model",
      "Save",
      "No other AI models are available.",
      "The saved model is no longer allowed. The default model is used.",
    ]) {
      expect(screen.getByText(text)).toBeTruthy();
      expect(english.has(text)).toBe(true);
    }
    expect((tools as Record<string, string>)["CONFIGURE.AI_MODEL_DEFAULT_OPTION"]).toBe(
      "Default ({{name}})",
    );
    expect((tools as Record<string, string>)["CONFIGURE.AI_MODEL_SAVED"]).toBe(
      "AI translation model saved.",
    );
    expect((tools as Record<string, string>)["CONFIGURE.AI_MODELS_LOAD_FAILED"]).toBe(
      "AI models could not be loaded.",
    );
  });
});
