import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { IConfigValueRow, ISecretRow } from "@/modules/logic/function-app/hooks/use-project-config";

const service = vi.hoisted(() => ({
  getSettings: vi.fn(),
  updateSettings: vi.fn(),
  setConfigValue: vi.fn(),
  removeConfigValue: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: service }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

const project = vi.hoisted(() => ({
  state: { config: [] as IConfigValueRow[], secrets: [] as ISecretRow[], missingConfig: [] as IConfigValueRow[], missingSecrets: [] as ISecretRow[] },
}));
vi.mock("@/modules/logic/function-app/hooks/use-project-config", () => ({
  useProjectConfig: () => ({ ...project.state, isLoading: false, isError: false, refetch: vi.fn() }),
}));

import { ConfigSection } from "@/modules/logic/function-app/components/settings-editor/sections/config-section";

const MONGO = "MONGO_URL";
const MAIL_HOST = "MAIL_HOST";
const EDIT_MAIL = "Edit MAIL_HOST";
const LIVE_NOTE = "Live on the next call · no deploy";
const SEND_MAIL = "send-mail";
const CREATE_ORDER = "create-order";

const given = (config: IConfigValueRow[], secrets: ISecretRow[] = []) => {
  project.state = {
    config,
    secrets,
    missingConfig: config.filter((row) => !row.isSet && row.usedBy.length > 0),
    missingSecrets: secrets.filter((row) => row.isSet === false),
  };
};

const show = () =>
  renderWithProviders(
    <MemoryRouter>
      <ConfigSection />
    </MemoryRouter>,
  );

describe("ConfigSection values", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    service.setConfigValue.mockResolvedValue({ config: {}, version: 2 });
    service.removeConfigValue.mockResolvedValue({ config: {}, version: 3 });
  });

  it("ShowsNameValueAndWhoReadsIt_AndNotUsedYetForAnUnreadValue", () => {
    given([
      { name: MAIL_HOST, value: "smtp.example.com", isSet: true, usedBy: [SEND_MAIL, CREATE_ORDER] },
      { name: "OLD_FLAG", value: "1", isSet: true, usedBy: [] },
    ]);
    show();

    const mail = screen.getByText(MAIL_HOST).closest("tr") as HTMLElement;
    expect(within(mail).getByText("smtp.example.com")).toBeInTheDocument();
    expect(within(mail).getByText(SEND_MAIL)).toBeInTheDocument();
    expect(within(mail).getByText(CREATE_ORDER)).toBeInTheDocument();
    const old = screen.getByText("OLD_FLAG").closest("tr") as HTMLElement;
    expect(within(old).getByText("Not used yet")).toBeInTheDocument();
  });

  it("ValueNobodyReadsYet_ShowsNotUsedYetAndCanBeDeleted_AfterConfirm", async () => {
    given([{ name: "OLD_FLAG", value: "1", isSet: true, usedBy: [] }]);
    show();

    fireEvent.click(screen.getByRole("button", { name: "Delete OLD_FLAG" }));
    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(service.removeConfigValue).toHaveBeenCalledWith("OLD_FLAG"));
  });

  it("ValueInUse_DeleteIsDisabled_AndTheTooltipNamesTheReaders", () => {
    given([{ name: MAIL_HOST, value: "x", isSet: true, usedBy: [SEND_MAIL, CREATE_ORDER] }]);
    show();

    const button = screen.getByRole("button", { name: "Delete MAIL_HOST" });

    expect(button).toBeDisabled();
    expect(button).toHaveAttribute("title", `Read by ${SEND_MAIL}, ${CREATE_ORDER}. Remove it from the code first.`);
    fireEvent.click(button);
    expect(service.removeConfigValue).not.toHaveBeenCalled();
  });

  it("Edit_SavesInline_WithTheLiveNote_AndCancelLeavesTheValue", async () => {
    given([{ name: MAIL_HOST, value: "old", isSet: true, usedBy: [SEND_MAIL] }]);
    show();

    fireEvent.click(screen.getByRole("button", { name: EDIT_MAIL }));
    expect(screen.getByText(LIVE_NOTE)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/Value for/), { target: { value: "new" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => expect(service.setConfigValue).toHaveBeenCalledWith(MAIL_HOST, "new"));
    await waitFor(() => expect(screen.queryByText(LIVE_NOTE)).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole("button", { name: EDIT_MAIL }));
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByText(LIVE_NOTE)).not.toBeInTheDocument();
    expect(service.setConfigValue).toHaveBeenCalledTimes(1);
  });

  it("MissingValue_ShowsNotSetAndAddValue_AndTheWarning", async () => {
    given([{ name: "MAIL_FROM", isSet: false, usedBy: [SEND_MAIL] }]);
    show();

    expect(screen.getByRole("alert")).toHaveTextContent("0 secret(s) and 1 config value(s) are not set");
    fireEvent.click(screen.getByRole("button", { name: "Add a value for MAIL_FROM" }));
    fireEvent.change(screen.getByLabelText(/Value for/), { target: { value: "me@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => expect(service.setConfigValue).toHaveBeenCalledWith("MAIL_FROM", "me@example.com"));
  });

  it("AddRow_UsesTheServerNameRule_AndSavesAValidOne", async () => {
    given([{ name: "EXISTING", value: "1", isSet: true, usedBy: [] }]);
    show();
    const form = screen.getByRole("form", { name: "Add a config value" });
    const name = within(form).getByLabelText("Name");
    const add = within(form).getByRole("button", { name: "Add value" });

    fireEvent.change(name, { target: { value: "bad name!" } });
    expect(screen.getByRole("alert")).toHaveTextContent("Use letters, digits and . _ - only");
    expect(add).toBeDisabled();

    fireEvent.change(name, { target: { value: "EXISTING" } });
    expect(screen.getByRole("alert")).toHaveTextContent("already exists");
    expect(add).toBeDisabled();

    fireEvent.change(name, { target: { value: "NEW.KEY-1" } });
    fireEvent.change(within(form).getByLabelText("Value"), { target: { value: "v" } });
    expect(add).toBeEnabled();
    fireEvent.click(add);

    await waitFor(() => expect(service.setConfigValue).toHaveBeenCalledWith("NEW.KEY-1", "v"));
  });

  it("SaveFailure_ShowsNothingSavedAndKeepsTheEditorOpen", async () => {
    service.setConfigValue.mockRejectedValue({ status: 409, errors: { message: "Changed elsewhere" } });
    given([{ name: MAIL_HOST, value: "old", isSet: true, usedBy: [] }]);
    show();

    fireEvent.click(screen.getByRole("button", { name: EDIT_MAIL }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => expect(service.setConfigValue).toHaveBeenCalled());
    expect(screen.getByText(LIVE_NOTE)).toBeInTheDocument();
  });
});

describe("ConfigSection secrets", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    service.getSettings.mockResolvedValue({ secretNames: ["OTHER"], version: 3 });
    service.updateSettings.mockResolvedValue({ secretNames: ["OTHER", MONGO], version: 4 });
  });

  it("EachNotSetReason_ShowsItsOwnTextAndAction", () => {
    given(
      [],
      [
        { name: "A_MISSING", isSet: false, reason: "missing", usedBy: ["a"] },
        { name: "B_BLOCKED", isSet: false, reason: "notAllowed", usedBy: ["a"] },
        { name: "C_TWICE", isSet: false, reason: "duplicate", usedBy: [] },
      ],
    );
    show();

    expect(screen.getByText("No secret with this name")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Add secret/ })).toHaveAttribute("href", "/p/secret-management/secret");
    expect(screen.getByText("Exists, but functions may not read it")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Allow functions to read the secret B_BLOCKED/ })).toBeInTheDocument();
    expect(screen.getByText("Two secrets have this name")).toBeInTheDocument();
    expect(screen.getAllByRole("link", { name: /Open Secrets$/ }).length).toBeGreaterThan(0);
  });

  it("SetSecret_ShowsSetAndNeverAValue_NoAction", () => {
    given([], [{ name: MONGO, isSet: true, reason: "ok", usedBy: ["orders"] }]);
    show();

    const row = screen.getByText(MONGO).closest("tr") as HTMLElement;
    expect(within(row).getByText("Set")).toBeInTheDocument();
    expect(within(row).queryByRole("button", { name: /Allow|Add/ })).not.toBeInTheDocument();
    expect(within(row).queryByRole("link")).not.toBeInTheDocument();
  });

  it("Allow_AddsTheNameToTheListReadJustNow_KeepingTheOthers", async () => {
    given([], [{ name: MONGO, isSet: false, reason: "notAllowed", usedBy: [] }]);
    show();

    fireEvent.click(screen.getByRole("button", { name: /Allow functions to read the secret/ }));

    await waitFor(() => expect(service.updateSettings).toHaveBeenCalledWith({ secretNames: ["OTHER", MONGO], expectedVersion: 3 }));
  });

  it("Allow_WhenSomeoneAlreadyAllowedTheName_WritesNothing", async () => {
    service.getSettings.mockResolvedValue({ secretNames: [MONGO], version: 4 });
    given([], [{ name: MONGO, isSet: false, reason: "notAllowed", usedBy: [] }]);
    show();

    fireEvent.click(screen.getByRole("button", { name: /Allow functions to read the secret/ }));

    await waitFor(() => expect(service.getSettings).toHaveBeenCalled());
    expect(service.updateSettings).not.toHaveBeenCalled();
  });
});
