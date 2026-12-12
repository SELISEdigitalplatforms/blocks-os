import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({
  getSettings: vi.fn(),
  updateSettings: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: service }));

import { PauseSection } from "@/modules/logic/function-app/components/settings-editor/sections/pause-section";

const PAUSE_FUNCTION = "Pause function";
const show = () => renderWithProviders(<PauseSection functionId="orders" />);
/** The button is disabled until the settings are read. */
const enabledButton = async (name: string) => {
  const button = await screen.findByRole("button", { name });
  await waitFor(() => expect(button).toBeEnabled());
  return button;
};
const pauseButton = () => enabledButton(PAUSE_FUNCTION);

describe("PauseSection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    service.getSettings.mockResolvedValue(settingsFixture({ pausedFunctions: ["other"] }));
    service.updateSettings.mockResolvedValue(settingsFixture({ pausedFunctions: ["other", "orders"] }));
  });

  it("Pause_AsksFirst_ThenAddsTheFunctionToTheListReadJustNow_KeepingTheOthers", async () => {
    show();

    fireEvent.click(await pauseButton());
    const dialog = await screen.findByRole("dialog");
    expect(service.updateSettings).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("button", { name: PAUSE_FUNCTION }));

    await waitFor(() => expect(service.updateSettings).toHaveBeenCalledWith({ pausedFunctions: ["other", "orders"], expectedVersion: 1 }));
  });

  it("Pause_WhenSomeoneAlreadyPausedItMeanwhile_WritesNothing", async () => {
    service.getSettings
      .mockResolvedValueOnce(settingsFixture({ pausedFunctions: [] }))
      .mockResolvedValue(settingsFixture({ pausedFunctions: ["orders"] }));
    show();

    fireEvent.click(await pauseButton());
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: PAUSE_FUNCTION }));

    await waitFor(() => expect(service.getSettings).toHaveBeenCalledTimes(2));
    expect(service.updateSettings).not.toHaveBeenCalled();
  });

  it("Resume_NeedsNoConfirm_AndKeepsTheOtherPausedFunctions", async () => {
    service.getSettings.mockResolvedValue(settingsFixture({ pausedFunctions: ["other", "orders"] }));
    service.updateSettings.mockResolvedValue(settingsFixture({ pausedFunctions: ["other"] }));
    show();

    fireEvent.click(await enabledButton("Resume function"));

    await waitFor(() => expect(service.updateSettings).toHaveBeenCalledWith({ pausedFunctions: ["other"], expectedVersion: 1 }));
  });
});
