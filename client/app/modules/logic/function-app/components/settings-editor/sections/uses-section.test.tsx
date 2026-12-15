import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const CREATE_ORDER = vi.hoisted(() => "create-order");
const NAMES = vi.hoisted(() => ({ shipped: "order-shipped", quiet: "quiet", builtIn: "iam-user-updated" }));
const USES_ROW = ".se-uses-row";
const NOT_SET = "Not set";
const SET = "Set";
const logs = vi.hoisted(() => ({ showLogs: vi.fn() }));
vi.mock("@/modules/logic/function-app/components/app-log/app-log-request", () => logs);
vi.mock("@/modules/logic/function-app/hooks/use-notification-configs", () => ({
  useNotificationConfigs: () => ({
    data: [
      { name: NAMES.shipped, isBuiltIn: false, isDisabled: false },
      { name: NAMES.quiet, isBuiltIn: false, isDisabled: true },
      { name: NAMES.builtIn, isBuiltIn: true, isDisabled: false },
    ],
    isLoading: false,
    isError: false,
  }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-package-list", () => ({ usePackageList: () => ({ packages: { zod: "3.0.0" }, isLoading: false }) }));
vi.mock("@/modules/logic/function-app/hooks/use-project-config", () => ({
  useProjectConfig: () => ({
    byFunction: new Map([
      [
        CREATE_ORDER,
        {
          config: [{ name: "MAIL_HOST" }, { name: "MAIL_FROM", from: "middleware/auth.ts" }],
          secrets: [{ name: "MONGO_URL" }],
          packages: ["zod", "dayjs"],
          notifications: [NAMES.builtIn, "missing", NAMES.shipped, NAMES.quiet],
        },
      ],
    ]),
    configIsSet: (name: string) => name === "MAIL_HOST",
    secretIsSet: () => false,
    isError: false,
  }),
}));

import { UsesSection } from "@/modules/logic/function-app/components/settings-editor/sections/uses-section";
import { HOME_PAGE, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";

/** The Notification link needs a router. */
const renderUses = (functionId: string) =>
  renderWithProviders(
    <MemoryRouter>
      <UsesSection functionId={functionId} />
    </MemoryRouter>,
  );

describe("UsesSection", () => {
  beforeEach(() => {
    logs.showLogs.mockClear();
    useSettingsNav.setState({ page: { kind: "function", functionId: CREATE_ORDER, section: "uses" } });
  });

  it("ListsConfigSecretsAndPackages_WithSetNotSetNotAdded", () => {
    renderUses(CREATE_ORDER);

    const config = screen.getByRole("region", { name: "Config values" });
    expect(within(config).getByText("MAIL_HOST").closest(USES_ROW)).toHaveTextContent(SET);
    expect(within(config).getByText("MAIL_FROM").closest(USES_ROW)).toHaveTextContent(NOT_SET);
    expect(within(config).getByText("from middleware/auth.ts")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "Secrets" })).getByText(NOT_SET)).toBeInTheDocument();
    const packages = screen.getByRole("region", { name: "Packages" });
    expect(within(packages).getByText("zod").closest(USES_ROW)).toHaveTextContent(SET);
    expect(within(packages).getByText("dayjs").closest(USES_ROW)).toHaveTextContent("Not added");
  });

  it("ListsTheNotificationsItSends_WithReadyNotFoundBuiltInTurnedOff_AndTheNotificationLink", () => {
    renderUses(CREATE_ORDER);

    const sends = screen.getByRole("region", { name: "Sends notifications" });
    expect(within(sends).getByText(NAMES.shipped).closest(USES_ROW)).toHaveTextContent("Ready");
    expect(within(sends).getByText("missing").closest(USES_ROW)).toHaveTextContent("Not found");
    expect(within(sends).getByText(NAMES.builtIn).closest(USES_ROW)).toHaveTextContent("Built-in: not allowed");
    expect(within(sends).getByText(NAMES.quiet).closest(USES_ROW)).toHaveTextContent("Turned off");
    expect(within(sends).getByRole("link", { name: "Open Secrets & Configs › Notification" }).getAttribute("href")).toContain("secret-management/notification");
  });

  it("EditInProject_GoesToConfigAndSecrets", () => {
    renderUses(CREATE_ORDER);

    fireEvent.click(screen.getByRole("button", { name: "Edit in Project · Config & secrets" }));

    expect(useSettingsNav.getState().page).toEqual(HOME_PAGE);
  });

  it("ShowLogs_FiltersTheBottomPanelToThisFunction", () => {
    renderUses(CREATE_ORDER);

    fireEvent.click(screen.getByRole("button", { name: "Show create-order logs" }));

    expect(logs.showLogs).toHaveBeenCalledWith(CREATE_ORDER);
  });

  it("AFunctionThatReadsNothing_SaysSo", () => {
    renderWithProviders(<UsesSection functionId="idle" />);

    expect(screen.getByText("No config values.")).toBeInTheDocument();
    expect(screen.getByText("No secrets.")).toBeInTheDocument();
    expect(screen.getByText("No packages.")).toBeInTheDocument();
    expect(screen.getByText("No notifications.")).toBeInTheDocument();
  });
});
