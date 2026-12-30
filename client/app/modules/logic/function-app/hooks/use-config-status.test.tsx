import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook, waitFor } from "@testing-library/react";
import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> & { setConfigValue: ReturnType<typeof vi.fn> } }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));

import { useConfigStatus, useSetConfigValue } from "@/modules/logic/function-app/hooks/use-config-status";
import { useUpdateFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";

/** The settings editor and the deploy review, open at once, asking for the same names in another order. */
const useBothViews = () => ({
  settings: useConfigStatus(["MAIL_HOST", "VAT_RATE"], ["API_KEY"]),
  review: useConfigStatus(["VAT_RATE", "MAIL_HOST"], ["API_KEY"], { enabled: true }),
  setValue: useSetConfigValue(),
  update: useUpdateFunctionAppSettings(),
});

describe("useConfigStatus", () => {
  beforeEach(() => {
    service.current = { ...createServiceMock(), setConfigValue: vi.fn().mockResolvedValue(settingsFixture()) };
    service.current.getConfigStatus.mockResolvedValue({ config: { MAIL_HOST: { set: false }, VAT_RATE: { set: true } }, secrets: { API_KEY: { set: true } } });
    service.current.updateSettings.mockResolvedValue(settingsFixture());
  });

  it("SameNames_AnyOrder_ShareOneRead", async () => {
    const { result } = renderHook(useBothViews, { wrapper: makeHookWrapper() });

    await waitFor(() => expect(result.current.review.data).toBeDefined());
    expect(result.current.settings.data).toEqual(result.current.review.data);
    expect(service.current.getConfigStatus).toHaveBeenCalledTimes(1);
  });

  it("ConfigValueSaved_EveryViewReadsAgain", async () => {
    const { result } = renderHook(useBothViews, { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.review.data).toBeDefined());

    await act(() => result.current.setValue.mutateAsync({ key: "MAIL_HOST", value: "smtp" }));

    await waitFor(() => expect(service.current.getConfigStatus).toHaveBeenCalledTimes(2));
  });

  it("SettingsUpdated_EveryViewReadsAgain", async () => {
    const { result } = renderHook(useBothViews, { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.review.data).toBeDefined());

    await act(() => result.current.update.mutateAsync({ secretNames: ["API_KEY"] }));

    await waitFor(() => expect(service.current.getConfigStatus).toHaveBeenCalledTimes(2));
  });
});
