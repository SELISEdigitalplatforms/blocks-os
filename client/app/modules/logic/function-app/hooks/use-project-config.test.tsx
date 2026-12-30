import { describe, expect, it, vi } from "vitest";
import { renderHook } from "@testing-library/react";
import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";

const state = vi.hoisted(() => ({
  settings: { config: { MAIL_HOST: "smtp", UNUSED: "x" } as Record<string, string> } as { config: Record<string, string> } | undefined,
  secrets: { CARRIER_KEY: { set: false, reason: "notAllowed" } } as Record<string, { set: boolean; reason?: string }>,
}));
const MAIL = "MAIL_HOST";

vi.mock("@/modules/logic/function-app/hooks/use-function-app-settings", () => ({
  useFunctionAppSettings: () => ({ data: state.settings, isLoading: false, isError: false, refetch: vi.fn() }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-config-status", () => ({
  useConfigStatus: () => ({ data: { config: {}, secrets: state.secrets }, isError: false, refetch: vi.fn() }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-app-model", () => ({
  useAppModel: () => ({
    workspace: undefined,
    snapshot: new Map([
      ["functions/orders.ts", "export default (ctx) => [ctx.config.MAIL_HOST, ctx.config.MAIL_FROM, ctx.secrets.get('CARRIER_KEY')];"],
      ["functions/ship.ts", "export default (ctx) => ctx.config.MAIL_HOST;"],
    ]),
    functions: ["orders", "ship"].map((id) => ({ id, name: id, visibility: "private", triggers: ["http"], routes: [], tags: [], skipMiddleware: [] })),
    activeMiddleware: [],
    isLoading: false,
  }),
}));

import { useProjectConfig } from "@/modules/logic/function-app/hooks/use-project-config";

const run = () => renderHook(() => useProjectConfig(), { wrapper: makeHookWrapper() }).result.current;

describe("useProjectConfig", () => {
  it("RowsAreSavedValuesPlusNamesTheCodeReads_WithWhoReadsEach", () => {
    const { config } = run();

    expect(config.map((row) => [row.name, row.isSet, row.usedBy])).toEqual([
      ["MAIL_FROM", false, ["orders"]],
      [MAIL, true, ["orders", "ship"]],
      ["UNUSED", true, []],
    ]);
    expect(config.find((row) => row.name === MAIL)?.value).toBe("smtp");
  });

  it("MissingNamesCountOnlyWhenSomeFunctionReadsThem", () => {
    const { missingConfig, missingSecrets, notSetFor } = run();

    expect(missingConfig.map((row) => row.name)).toEqual(["MAIL_FROM"]);
    expect(missingSecrets.map((row) => row.name)).toEqual(["CARRIER_KEY"]);
    expect(notSetFor("orders")).toBe(2);
    expect(notSetFor("ship")).toBe(0);
    expect(notSetFor("nobody")).toBe(0);
  });

  it("SecretRowsCarryTheReason_NeverAValue", () => {
    const { secrets } = run();

    expect(secrets).toEqual([{ name: "CARRIER_KEY", isSet: false, reason: "notAllowed", usedBy: ["orders"] }]);
  });

  it("WhileTheSettingsAreNotLoaded_NothingIsCountedAsMissing", () => {
    state.settings = undefined;
    const { missingConfig, notSetFor, configIsSet } = run();
    state.settings = { config: { MAIL_HOST: "smtp", UNUSED: "x" } };

    expect(missingConfig).toEqual([]);
    expect(notSetFor("orders")).toBe(1);
    expect(configIsSet(MAIL)).toBeNull();
  });
});
