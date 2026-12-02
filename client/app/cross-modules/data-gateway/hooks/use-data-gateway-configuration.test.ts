import { createWrapper } from "@/test-utils/test-providers/query-client";
import { act, renderHook, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import {
  mockDataGatewayConfig,
  mockDataGatewayServiceFactory,
  mockSaveCreatePayload,
  mockSuccessResponse,
} from "../test-utils/__mocks__";
import { dataGatewayService } from "@/cross-modules/data-gateway/services/data-gateway.service";
import {
  useAtomicBatchAvailability,
  useGetDataGatewayConfiguration,
  useSaveDataGatewayConfiguration,
} from "./use-data-gateway-configuration";

const mockGetState = vi.fn(() => ({
  selectedProject: { tenantId: "t1", tenantSlug: "slug1" },
}));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const useProjectStore = () => mockGetState();
  (useProjectStore as unknown as { getState: () => unknown }).getState = () => mockGetState();
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()), useProjectStore };
});

vi.mock("@/cross-modules/data-gateway/services/data-gateway.service", () =>
  mockDataGatewayServiceFactory(),
);

describe("DataGateway Configuration Hooks", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    mockGetState.mockReturnValue({ selectedProject: { tenantId: "t1", tenantSlug: "slug1" } });
  });

  // ─── useGetDataGatewayConfiguration ────────────────────────────────────────
  // There is at most one configuration - no project key is sent, the ambient tenant decides it.

  describe("useGetDataGatewayConfiguration", () => {
    it("should fetch the single configuration", async () => {
      vi.mocked(dataGatewayService.configuration.get).mockResolvedValue(mockDataGatewayConfig);

      const { result } = renderHook(() => useGetDataGatewayConfiguration(), {
        wrapper: createWrapper(),
      });

      expect(result.current.isLoading).toBe(true);

      await waitFor(() => expect(result.current.isSuccess).toBe(true));

      expect(dataGatewayService.configuration.get).toHaveBeenCalledWith();
      expect(result.current.data).toEqual(mockDataGatewayConfig);
    });

    it("should resolve to null/undefined when none exists yet", async () => {
      vi.mocked(dataGatewayService.configuration.get).mockResolvedValue(
        null as unknown as typeof mockDataGatewayConfig,
      );

      const { result } = renderHook(() => useGetDataGatewayConfiguration(), {
        wrapper: createWrapper(),
      });

      await waitFor(() => expect(result.current.isSuccess).toBe(true));

      expect(result.current.data).toBeNull();
    });

    it("should handle errors", async () => {
      vi.mocked(dataGatewayService.configuration.get).mockRejectedValue(
        new Error("Failed to fetch config"),
      );

      const { result } = renderHook(() => useGetDataGatewayConfiguration(), {
        wrapper: createWrapper(),
      });

      await waitFor(() => expect(result.current.isError).toBe(true));

      expect(result.current.error).toBeDefined();
    });
  });

  // ─── useSaveDataGatewayConfiguration ────────────────────────────────────────

  describe("useSaveDataGatewayConfiguration", () => {
    it("should save a data gateway configuration successfully", async () => {
      vi.mocked(dataGatewayService.configuration.save).mockResolvedValue(mockSuccessResponse);

      const { result } = renderHook(() => useSaveDataGatewayConfiguration(), {
        wrapper: createWrapper(),
      });

      result.current.mutate(mockSaveCreatePayload);

      await waitFor(() => expect(result.current.isSuccess).toBe(true));

      expect(dataGatewayService.configuration.save).toHaveBeenCalledWith(
        mockSaveCreatePayload,
        expect.anything(),
      );
      expect(result.current.data).toEqual(mockSuccessResponse);
    });

    it("should invalidate the configuration on success", async () => {
      vi.mocked(dataGatewayService.configuration.save).mockResolvedValue(mockSuccessResponse);
      vi.mocked(dataGatewayService.configuration.get).mockResolvedValue(mockDataGatewayConfig);

      const wrapper = createWrapper();

      const { result: getResult } = renderHook(() => useGetDataGatewayConfiguration(), {
        wrapper,
      });
      await waitFor(() => expect(getResult.current.isSuccess).toBe(true));

      const { result: saveResult } = renderHook(() => useSaveDataGatewayConfiguration(), {
        wrapper,
      });
      saveResult.current.mutate(mockSaveCreatePayload);

      await waitFor(() => expect(saveResult.current.isSuccess).toBe(true));

      await waitFor(() => {
        expect(dataGatewayService.configuration.get).toHaveBeenCalledTimes(2);
      });
    });

    it("should not invalidate the query when isSuccess is false", async () => {
      const failResponse = { errors: { connectionString: "required" }, isSuccess: false };
      vi.mocked(dataGatewayService.configuration.save).mockResolvedValue(failResponse);
      vi.mocked(dataGatewayService.configuration.get).mockResolvedValue(mockDataGatewayConfig);

      const wrapper = createWrapper();

      const { result: getResult } = renderHook(() => useGetDataGatewayConfiguration(), {
        wrapper,
      });
      await waitFor(() => expect(getResult.current.isSuccess).toBe(true));

      const { result: saveResult } = renderHook(() => useSaveDataGatewayConfiguration(), {
        wrapper,
      });
      saveResult.current.mutate(mockSaveCreatePayload);

      await waitFor(() => expect(saveResult.current.isSuccess).toBe(true));

      expect(dataGatewayService.configuration.get).toHaveBeenCalledTimes(1);
    });

    it("should handle save errors", async () => {
      vi.mocked(dataGatewayService.configuration.save).mockRejectedValue(
        new Error("Failed to save config"),
      );

      const { result } = renderHook(() => useSaveDataGatewayConfiguration(), {
        wrapper: createWrapper(),
      });

      result.current.mutate(mockSaveCreatePayload);

      await waitFor(() => expect(result.current.isError).toBe(true));

      expect(result.current.error).toEqual(
        expect.objectContaining({ message: "Failed to save config" }),
      );
    });
  });

  // ─── useAtomicBatchAvailability ─────────────────────────────────────────────

  describe("useAtomicBatchAvailability", () => {
    it("starts empty and calls nothing", () => {
      const { result } = renderHook(() => useAtomicBatchAvailability());
      expect(result.current.state).toBeNull();
      expect(dataGatewayService.configuration.getAtomicBatchAvailability).not.toHaveBeenCalled();
    });

    it("shows checking, then the answer", async () => {
      vi.mocked(dataGatewayService.configuration.getAtomicBatchAvailability).mockResolvedValue({
        availability: "available",
      });
      const { result } = renderHook(() => useAtomicBatchAvailability());

      act(() => result.current.check());
      expect(result.current.state).toBe("checking");

      await waitFor(() => expect(result.current.state).toBe("available"));
    });

    it("turns a failed call into unknown", async () => {
      vi.mocked(dataGatewayService.configuration.getAtomicBatchAvailability).mockRejectedValue(
        new Error("403"),
      );
      const { result } = renderHook(() => useAtomicBatchAvailability());

      act(() => result.current.check());

      await waitFor(() => expect(result.current.state).toBe("unknown"));
    });

    it("clears, and drops the answer of a cleared check", async () => {
      let answer!: (value: { availability: "available" }) => void;
      vi.mocked(dataGatewayService.configuration.getAtomicBatchAvailability).mockReturnValue(
        new Promise((resolve) => {
          answer = resolve;
        }),
      );
      const { result } = renderHook(() => useAtomicBatchAvailability());

      act(() => result.current.check());
      act(() => result.current.clear());
      expect(result.current.state).toBeNull();

      await act(async () => answer({ availability: "available" }));
      expect(result.current.state).toBeNull();
    });
  });
});
