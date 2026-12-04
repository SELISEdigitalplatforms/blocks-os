import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const service = vi.hoisted(() => ({
  getSettings: vi.fn(),
  updateSettings: vi.fn(),
  setConfigValue: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: service }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

import { ConfigSection, type IConfigRow } from "@/modules/logic/function-app/components/settings-editor/sections/config-section";

const MONGO = "MONGO_URL";

const show = (rows: IConfigRow[]) =>
  renderWithProviders(
    <MemoryRouter>
      <ConfigSection rows={rows} isError={false} />
    </MemoryRouter>,
  );

describe("ConfigSection secrets", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    service.getSettings.mockResolvedValue({ secretNames: ["OTHER"], version: 3 });
    service.updateSettings.mockResolvedValue({ secretNames: ["OTHER", MONGO], version: 4 });
  });

  it("EachNotSetReason_ShowsItsOwnTextAndAction", () => {
    show([
      { name: "A_MISSING", kind: "secret", isSet: false, reason: "missing" },
      { name: "B_BLOCKED", kind: "secret", isSet: false, reason: "notAllowed" },
      { name: "C_TWICE", kind: "secret", isSet: false, reason: "duplicate" },
    ]);

    expect(screen.getByText("No secret with this name")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Add secret/ })).toBeInTheDocument();
    expect(screen.getByText("Exists, but functions may not read it")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Allow functions to read the secret B_BLOCKED/ })).toBeInTheDocument();
    expect(screen.getByText("Two secrets have this name")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Open Secrets$/ })).toBeInTheDocument();
  });

  it("Allow_AddsTheNameToTheListReadJustNow_KeepingTheOthers", async () => {
    show([{ name: MONGO, kind: "secret", isSet: false, reason: "notAllowed" }]);

    fireEvent.click(screen.getByRole("button", { name: /Allow functions to read the secret/ }));

    await waitFor(() => expect(service.updateSettings).toHaveBeenCalledWith({ secretNames: ["OTHER", MONGO] }));
  });

  it("Allow_WhenSomeoneAlreadyAllowedTheName_WritesNothing", async () => {
    service.getSettings.mockResolvedValue({ secretNames: [MONGO], version: 4 });
    show([{ name: MONGO, kind: "secret", isSet: false, reason: "notAllowed" }]);

    fireEvent.click(screen.getByRole("button", { name: /Allow functions to read the secret/ }));

    await waitFor(() => expect(service.getSettings).toHaveBeenCalled());
    expect(service.updateSettings).not.toHaveBeenCalled();
  });

  it("RowFromAMiddleware_NamesTheFile", () => {
    show([{ name: "ISSUER", kind: "config", isSet: true, from: "middleware/auth.ts" }]);

    expect(screen.getByText("from middleware/auth.ts")).toBeInTheDocument();
  });
});
