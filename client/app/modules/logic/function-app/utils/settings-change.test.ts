import { beforeEach, describe, expect, it, vi } from "vitest";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));

import { changeSettings } from "@/modules/logic/function-app/utils/settings-change";

const stale = { status: 409, errors: { code: "FN_CONFLICT", message: "The settings changed since you loaded them; reload and try again." } };
const pause = (id: string) => (current: { pausedFunctions: string[] }) => ({ pausedFunctions: [...current.pausedFunctions, id] });

describe("changeSettings (read, change, write with the version)", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("SendsTheVersionItRead_SoTheServerCanRefuseAStaleList", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ version: 4, pausedFunctions: ["a"] }));
    service.current.updateSettings.mockResolvedValue(settingsFixture({ version: 5 }));

    await changeSettings(pause("b"));

    expect(service.current.updateSettings).toHaveBeenCalledWith({ pausedFunctions: ["a", "b"], expectedVersion: 4 });
  });

  it("ConcurrentEdit_409_ReadsAgain_AndKeepsTheOtherChange", async () => {
    // Another tab paused "x" between our read and our write.
    service.current.getSettings
      .mockResolvedValueOnce(settingsFixture({ version: 4, pausedFunctions: [] }))
      .mockResolvedValueOnce(settingsFixture({ version: 5, pausedFunctions: ["x"] }));
    service.current.updateSettings.mockRejectedValueOnce(stale).mockResolvedValueOnce(settingsFixture({ version: 6 }));

    await changeSettings(pause("b"));

    expect(service.current.updateSettings).toHaveBeenLastCalledWith({ pausedFunctions: ["x", "b"], expectedVersion: 5 });
  });

  it("StillStaleAfterThreeTries_ThrowsThe409", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.updateSettings.mockRejectedValue(stale);

    await expect(changeSettings(pause("b"))).rejects.toBe(stale);
    expect(service.current.updateSettings).toHaveBeenCalledTimes(3);
  });

  it("NothingToChange_WritesNothing", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ pausedFunctions: ["b"] }));

    await changeSettings(() => null);

    expect(service.current.updateSettings).not.toHaveBeenCalled();
  });

  it("AnotherError_IsNotRetried", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.updateSettings.mockRejectedValue({ status: 403, errors: { code: "FN_FORBIDDEN" } });

    await expect(changeSettings(pause("b"))).rejects.toMatchObject({ status: 403 });
    expect(service.current.updateSettings).toHaveBeenCalledTimes(1);
  });
});
