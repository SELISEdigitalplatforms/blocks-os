import { afterEach, describe, expect, it, vi } from "vitest";
import { render, renderHook, screen, waitFor } from "@testing-library/react";
import { FALLBACK_RULES, FALLBACK_SDK_TYPES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { RulesStatusItem } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { useFnRulesStore } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { useFnRulesSync } from "@/modules/logic/function-app/hooks/use-fn-rules";
import { fnRulesService } from "@/modules/logic/function-app/services/fn-rules.service";
import { createWrapper } from "@/modules/logic/test-utils/test-providers/query-client";

const SERVED_SDK = { version: "s1", files: { "functions.d.ts": "export interface FnContext {}", "globals.d.ts": "export {};" } };
const BASIC_CHECKS = "Basic checks";
const initial = useFnRulesStore.getState();

afterEach(() => {
  vi.restoreAllMocks();
  useFnRulesStore.setState(initial, true);
});

describe("useFnRulesSync", () => {
  it("TheServiceAnswers_ItsRulesAndTypesAreUsed_AndNoNoticeShows", async () => {
    vi.spyOn(fnRulesService, "getRules").mockResolvedValue({ ...FALLBACK_RULES, version: "v9", workspace: { ...FALLBACK_RULES.workspace, maxSubFolders: 2 } });
    vi.spyOn(fnRulesService, "getSdkTypes").mockResolvedValue(SERVED_SDK);
    renderHook(() => useFnRulesSync(), { wrapper: createWrapper() });

    await waitFor(() => expect(useFnRulesStore.getState().sdkSource).toBe("service"));
    await waitFor(() => expect(useFnRulesStore.getState().rulesSource).toBe("service"));
    expect(useFnRulesStore.getState().rules.workspace.maxSubFolders).toBe(2);
    expect(useFnRulesStore.getState().sdkTypes).toEqual(SERVED_SDK);
    render(<RulesStatusItem />);
    expect(screen.queryByText(BASIC_CHECKS)).toBeNull();
  });

  it("TheServiceCannotBeReached_TheBuiltInRulesStay_AndAQuietNoticeShows", async () => {
    vi.spyOn(fnRulesService, "getRules").mockRejectedValue(new Error("offline"));
    vi.spyOn(fnRulesService, "getSdkTypes").mockRejectedValue(new Error("offline"));
    renderHook(() => useFnRulesSync(), { wrapper: createWrapper() });

    await waitFor(() => expect(useFnRulesStore.getState().rulesSource).toBe("built-in"), { timeout: 5000 });
    await waitFor(() => expect(useFnRulesStore.getState().sdkSource).toBe("built-in"), { timeout: 5000 });
    expect(useFnRulesStore.getState().rules).toEqual(FALLBACK_RULES);
    expect(useFnRulesStore.getState().sdkTypes).toEqual(FALLBACK_SDK_TYPES);
    render(<RulesStatusItem />);
    expect(screen.getByText(BASIC_CHECKS)).toBeInTheDocument();
  });
});
