import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";

const h = vi.hoisted(() => ({
  save: vi.fn(),
  isPending: false,
  toast: vi.fn(),
  showErrorToast: vi.fn(),
  configsArgs: [] as unknown[][],
  templateIds: [] as Array<string | undefined>,
  configurations: [] as Record<string, unknown>[] | undefined,
  data: {
    organizations: [] as Array<{ itemId: string; name: string }>,
    copies: new Map(),
    isLoading: false,
    isError: false,
    refetch: vi.fn(),
    hasNextPage: false,
    fetchNextPage: vi.fn(),
    isFetchingNextPage: false,
    copiesLoading: false,
    copiesError: false,
    refetchCopies: vi.fn(),
  },
}));

vi.mock("@blocks-communication/mail/hooks/use-template-copy", () => ({
  useOrganizationChecklistData: (templateId?: string) => {
    h.templateIds.push(templateId);
    return h.data;
  },
}));
vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailSecretConfigs: (...args: unknown[]) => {
    h.configsArgs.push(args);
    return { data: h.configurations && { configurations: h.configurations } };
  },
  useSetOrganizationDefaults: () => ({ mutateAsync: h.save, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: h.toast, showErrorToast: h.showErrorToast }));

import { DefaultForOrganizationsDialog, defaultTodayOf } from "./default-for-organizations";

const g2 = {
  itemId: "g2",
  name: "Gamil Test 2",
  isInbound: false,
  isDefault: false,
  organizationId: "default",
  defaultForOrganizationIds: ["acme", "initech"],
} as IEmailConfig;
const platform = { itemId: "p", name: "Default", isDefault: true, organizationId: "default" };
const project = { itemId: "pf", name: "Project SMTP", isProjectFallback: true };
const g3 = { itemId: "g3", name: "Gamil Test 3", defaultForOrganizationIds: ["globex"] };
const acmeOwn = {
  itemId: "a1",
  name: "Acme SES",
  organizationId: "acme",
  isOrganizationDefault: true,
};

const page1 = [
  { itemId: "acme", name: "Acme Corp" },
  { itemId: "globex", name: "Globex" },
];
const page2 = [...page1, { itemId: "initech", name: "Initech" }];

const renderDialog = (config: IEmailConfig = g2) => {
  const onClose = vi.fn();
  const view = () => (
    <Dialog open>
      <DefaultForOrganizationsDialog config={config} onClose={onClose} />
    </Dialog>
  );
  const { rerender } = render(view());
  return { onClose, user: userEvent.setup(), rerender: () => rerender(view()) };
};

const row = (name: string) => screen.getByRole("checkbox", { name });
const saveButton = () => screen.getByRole("button", { name: "Save" });

describe("defaultTodayOf", () => {
  const configs = [platform, project, g2, g3, acmeOwn] as unknown as IEmailConfig[];

  it("names the own default, another shared one, then the project and platform defaults", () => {
    expect(defaultTodayOf(configs, "acme", "g2")).toEqual({ key: "TODAY_OWN", name: "Acme SES" });
    expect(defaultTodayOf(configs, "globex", "g2")).toEqual({
      key: "TODAY_SHARED",
      name: "Gamil Test 3",
    });
    // Listed on this configuration only: not "another" shared one.
    expect(defaultTodayOf(configs, "initech", "g2")).toEqual({
      key: "TODAY_PROJECT",
      name: "Project SMTP",
    });
    const noProject = [platform, g2] as unknown as IEmailConfig[];
    expect(defaultTodayOf(noProject, "initech", "g2")).toEqual({
      key: "TODAY_PLATFORM",
      name: "Default",
    });
    expect(defaultTodayOf([], "initech", "g2")).toBeUndefined();
  });

  it("skips inbound configurations", () => {
    const inbound = [{ ...acmeOwn, isInbound: true }] as unknown as IEmailConfig[];
    expect(defaultTodayOf(inbound, "acme", "g2")).toBeUndefined();
  });
});

describe("DefaultForOrganizationsDialog (H1, H2, C15, design G)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.configsArgs = [];
    h.templateIds = [];
    h.configurations = [platform, project, g2, g3, acmeOwn];
    h.data = { ...h.data, organizations: page1, hasNextPage: true };
    h.save.mockResolvedValue({ isSuccess: true, errors: null, itemId: "g2" });
  });

  it("lists enabled organizations with the card's ticked and each one's default today (H1)", () => {
    renderDialog();

    expect(screen.getByRole("heading", { name: "Default for organizations" })).toBeTruthy();
    expect(
      screen.getByText(
        'Gamil Test 2 is used by the organizations you pick whenever they have no default of their own. Their templates set to "Organization default" then send through it.',
      ),
    ).toBeTruthy();
    // No template: the checklist looks up no copies; the column reads every configuration.
    expect(h.templateIds).toEqual(expect.arrayContaining([undefined]));
    // No organization: every configuration with its full list.
    expect(h.configsArgs.at(-1)).toEqual([]);
    expect(screen.getByText("Default today")).toBeTruthy();
    expect(row("Acme Corp")).toBeChecked();
    expect(row("Globex")).not.toBeChecked();
    expect(screen.getByText("Acme SES (its own) · stays first")).toBeTruthy();
    expect(screen.getByText("Gamil Test 3 (shared) · moves here")).toBeTruthy();
    // Counted by id, including the ticked organization on a page not loaded yet.
    expect(screen.getByText("2 organizations selected").tagName).toBe("OUTPUT");
    expect(screen.getByText("2 organizations selected").getAttribute("aria-live")).toBe("polite");
  });

  it("names the project or platform default for organizations without another", () => {
    h.data = { ...h.data, organizations: page2, hasNextPage: false };
    const { rerender } = renderDialog();
    expect(screen.getByText("Project SMTP (project default)")).toBeTruthy();

    h.configurations = [platform, g2];
    rerender();
    expect(screen.getAllByText("Default (platform default)").length).toBeGreaterThan(0);
  });

  it("leaves the column empty until the configurations load", () => {
    h.configurations = undefined;
    renderDialog();
    expect(screen.getByText("Default today")).toBeTruthy();
    expect(
      screen.queryByText(/\(its own\)|\(shared\)|project default\)|platform default\)/),
    ).toBeNull();
    expect(row("Acme Corp")).toBeChecked();
  });

  it("keeps the selection across pages and sends only what changed (H2)", async () => {
    const { user, rerender, onClose } = renderDialog();
    expect(saveButton()).toHaveProperty("disabled", true);

    await user.click(row("Globex"));
    // The next page arrives: its initially ticked organization is still ticked.
    h.data = { ...h.data, organizations: page2, hasNextPage: false };
    rerender();
    expect(row("Initech")).toBeChecked();
    expect(row("Globex")).toBeChecked();
    await user.click(row("Initech"));
    expect(screen.getByText("2 organizations selected")).toBeTruthy();

    await user.click(saveButton());

    expect(h.save).toHaveBeenCalledWith({
      configurationId: "g2",
      add: ["globex"],
      remove: ["initech"],
    });
    await waitFor(() =>
      expect(h.toast).toHaveBeenCalledWith({
        variant: "success",
        title: "Success",
        description: "Saved. Gamil Test 2 is the default for 2 organizations.",
      }),
    );
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("disables Save again when the selection is back to where it started (C15)", async () => {
    const { user } = renderDialog();
    await user.click(row("Acme Corp"));
    expect(saveButton()).toHaveProperty("disabled", false);
    await user.click(row("Acme Corp"));
    expect(saveButton()).toHaveProperty("disabled", true);
  });

  it("disables Save while the request is pending (C15)", async () => {
    h.isPending = true;
    const { user } = renderDialog();
    await user.click(row("Globex"));
    expect(saveButton()).toHaveProperty("disabled", true);
  });

  it("starts empty for a configuration without a list", async () => {
    const { user } = renderDialog({ ...g2, defaultForOrganizationIds: undefined });
    expect(screen.getByText("0 organizations selected")).toBeTruthy();
    await user.click(row("Acme Corp"));
    await user.click(saveButton());
    expect(h.save).toHaveBeenCalledWith({ configurationId: "g2", add: ["acme"], remove: [] });
  });

  it("keeps the dialog and the selection when the save is refused (C15)", async () => {
    const errors = { Add: "Some organizations were not found or are disabled" };
    h.save.mockResolvedValue({ isSuccess: false, errors, itemId: "g2" });
    const { user, onClose } = renderDialog();

    await user.click(row("Globex"));
    await user.click(saveButton());

    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors }));
    expect(onClose).not.toHaveBeenCalled();
    expect(h.toast).not.toHaveBeenCalled();
    expect(row("Globex")).toBeChecked();
    expect(saveButton()).toHaveProperty("disabled", false);
  });

  it("shows the server's message when the request fails, and a generic one without it (C15)", async () => {
    const errors = { ConfigurationId: "Configuration not found" };
    h.save.mockRejectedValueOnce({ errors }).mockRejectedValueOnce(new Error("network"));
    const { user, onClose } = renderDialog();

    await user.click(row("Globex"));
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors }));
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: undefined }));
    expect(onClose).not.toHaveBeenCalled();
  });

  it("closes on Cancel without saving", async () => {
    const { user, onClose } = renderDialog();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(h.save).not.toHaveBeenCalled();
  });
});
