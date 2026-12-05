import { describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const CODE_PATH = "functions/send-mail/index.ts";

const model = vi.hoisted(() => ({
  snapshot: new Map<string, string>([
    ["functions/send-mail/index.ts", "export default async (ctx) => [ctx.config.MAIL_HOST, ctx.config.MAIL_FROM];"],
  ]),
}));

vi.mock("@/modules/logic/function-app/hooks/use-app-model", () => ({
  useAppModel: () => ({ workspace: undefined, snapshot: model.snapshot, functions: [], activeMiddleware: [] }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-package-list", () => ({ usePackageList: () => ({ packages: {} }) }));
vi.mock("@/modules/logic/function-app/components/settings-editor/hooks/use-auto-saved-settings", () => ({
  useAutoSavedSettings: () => ({ value: {}, patch: vi.fn() }),
}));
vi.mock("@/modules/logic/function-app/components/settings-editor/hooks/use-config-status", () => ({
  useConfigStatus: () => ({
    data: { config: { MAIL_HOST: { set: true }, MAIL_FROM: { set: false } }, secrets: {} },
    isError: false,
  }),
}));
vi.mock("@/modules/logic/function-app/components/settings-editor/sections/trigger-section", () => ({
  TriggerSection: () => <div>trigger section</div>,
}));

import { FunctionSettings } from "@/modules/logic/function-app/components/settings-editor/function-settings";

describe("FunctionSettings", () => {
  // `notSet` once read `config` before its declaration, which threw on every render.
  it("renders and counts the config names that are not set in the menu", () => {
    renderWithProviders(<FunctionSettings functionId="send-mail" codePath={CODE_PATH} />);

    expect(screen.getByText("trigger section")).toBeInTheDocument();
    expect(screen.getByText("1 not set")).toBeInTheDocument();
  });
});
