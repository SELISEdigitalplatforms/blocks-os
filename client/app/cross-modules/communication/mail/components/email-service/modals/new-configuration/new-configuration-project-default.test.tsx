import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { MailServiceProvider, type IEmailConfig } from "../../../../models/email";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  toast: vi.fn(),
  showErrorToast: vi.fn(),
  comboboxProps: [] as Record<string, unknown>[],
}));

vi.mock("../../../../hooks/use-email-config", () => ({
  useSaveEmailConfig: () => ({ mutateAsync: h.mutateAsync, isPending: false }),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: h.toast, showErrorToast: h.showErrorToast }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));
// The shared combobox has its own tests; a stand-in records its props and toggles between
// "globex" and the Default organization.
vi.mock("@blocks-idp/iam/components/organization-combobox", () => ({
  OrganizationCombobox: (
    props: Record<string, unknown> & { onValueChange: (id: string) => void; value: string },
  ) => {
    h.comboboxProps.push(props);
    return (
      <button
        type="button"
        data-testid="organization-picker"
        onClick={() => props.onValueChange(props.value === "globex" ? "default" : "globex")}
      >
        {props.value}
      </button>
    );
  },
}));

const { default: NewConfiguration } = await import("./new-configuration");

const acme = { id: "acme", name: "Acme Corp" };

const renderModal = (props: Partial<React.ComponentProps<typeof NewConfiguration>> = {}) =>
  render(
    <Dialog open>
      <NewConfiguration dialogTitle="Add Configuration" onClose={vi.fn()} {...props} />
    </Dialog>,
  );

const fillValidOutbound = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.type(screen.getByPlaceholderText("Enter name"), "Acme Transactional");
  await user.type(screen.getByPlaceholderText("Enter Host"), "smtp.example.com");
  await user.type(screen.getByPlaceholderText("Enter port"), "587");
  await user.type(screen.getByPlaceholderText("Enter sender name"), "Acme Orders");
  await user.type(screen.getByPlaceholderText("Enter sender address"), "orders@acme.example");
  await user.type(screen.getByPlaceholderText("Enter sender username"), "smtp-user");
  await user.type(screen.getByPlaceholderText("Enter password"), "hunter2");
};

const save = async (user: ReturnType<typeof userEvent.setup>) => {
  const button = screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
  await waitFor(() => expect(button.disabled).toBe(false));
  await user.click(button);
  await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
  return h.mutateAsync.mock.calls[0][0];
};

const stored: IEmailConfig = {
  configurationId: "cfg-1",
  configurationName: "Acme SMTP",
  itemId: "cfg-1",
  name: "Acme SMTP",
  host: "smtp.example.com",
  port: 587,
  enableSSL: true,
  senderName: "Acme Orders",
  senderAddress: "orders@acme.example",
  senderUserName: "smtp-user",
  accountPassword: "",
  isDefault: false,
  isInbound: false,
  provider: MailServiceProvider.AmazonSes,
  organizationId: "acme",
  isOrganizationDefault: false,
};

const defaultOrganization = { id: "default", name: "Default organization" };
const gmail: IEmailConfig = {
  ...stored,
  configurationId: "gmail-1",
  itemId: "gmail-1",
  name: "Gmail Test",
  configurationName: "Gmail Test",
  organizationId: "default",
};
const projectDefaultBox = () => screen.queryByRole("checkbox", { name: "Use as project default" });
const HINT =
  "Every organization without a default of its own sends through this one instead of the platform default. Only one configuration can be the project default at a time; ticking this moves it here.";

describe("NewConfiguration project default (H4, C7, C13)", { timeout: 20_000 }, () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.comboboxProps = [];
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
  });

  it("offers it unticked on create without organizations, with its hint, and sends false", async () => {
    const user = userEvent.setup();
    renderModal();

    const box = projectDefaultBox();
    expect(box?.getAttribute("data-state")).toBe("unchecked");
    expect(screen.getByText(HINT)).toBeTruthy();

    await fillValidOutbound(user);
    const payload = await save(user);
    expect(payload.isProjectFallback).toBe(false);
  });

  it("sends true when ticked on create (H4)", async () => {
    const user = userEvent.setup();
    renderModal();

    await user.click(projectDefaultBox()!);
    await fillValidOutbound(user);
    const payload = await save(user);
    expect(payload.isProjectFallback).toBe(true);
  });

  it("offers it after the organization default on the Default organization's page", () => {
    renderModal({ organization: defaultOrganization, organizationHasDefault: true });
    const labels = screen
      .getAllByText(/^Use as (organization|project) default$/)
      .map((l) => l.textContent);
    expect(labels).toEqual(["Use as organization default", "Use as project default"]);
    expect(projectDefaultBox()?.getAttribute("data-state")).toBe("unchecked");
  });

  it("is not offered on another organization's page and the key is left out (C13, C7)", async () => {
    const user = userEvent.setup();
    renderModal({ organization: acme, organizationHasDefault: true });

    expect(projectDefaultBox()).toBeNull();
    await fillValidOutbound(user);
    const payload = await save(user);
    expect("isProjectFallback" in payload).toBe(false);
  });

  it("is withdrawn and reset when another organization is picked on create", async () => {
    const user = userEvent.setup();
    renderModal({ organization: defaultOrganization, organizationHasDefault: true });

    await user.click(projectDefaultBox()!);
    await user.click(screen.getByTestId("organization-picker"));
    expect(projectDefaultBox()).toBeNull();
    // Back to the Default organization: it starts unticked again.
    await user.click(screen.getByTestId("organization-picker"));
    expect(projectDefaultBox()?.getAttribute("data-state")).toBe("unchecked");
  });

  it("is not offered for inbound configurations (C13)", async () => {
    const user = userEvent.setup();
    renderModal();
    await user.click(screen.getAllByRole("combobox")[0]);
    await user.click(await screen.findByRole("option", { name: "Inbound" }));
    expect(projectDefaultBox()).toBeNull();
  });

  it("starts from the stored value on edit and sends it back (H4)", async () => {
    const user = userEvent.setup();
    renderModal({
      isEdit: true,
      previousData: { ...gmail, isProjectFallback: true },
      dialogTitle: "Edit Configuration",
    });

    expect(projectDefaultBox()?.getAttribute("data-state")).toBe("checked");
    await user.type(screen.getByPlaceholderText(/password/i), "hunter2");
    const button = screen.getByRole("button", { name: "Update Changes" }) as HTMLButtonElement;
    await waitFor(() => expect(button.disabled).toBe(false));
    await user.click(button);
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0].isProjectFallback).toBe(true);
  });

  it("starts unticked on edit of a configuration that isn't the project default", () => {
    renderModal({ isEdit: true, previousData: gmail, dialogTitle: "Edit Configuration" });
    expect(projectDefaultBox()?.getAttribute("data-state")).toBe("unchecked");
  });

  it("is not offered on edit of another organization's configuration (C13)", () => {
    renderModal({
      isEdit: true,
      previousData: stored,
      organization: acme,
      dialogTitle: "Edit Configuration",
    });
    expect(projectDefaultBox()).toBeNull();
  });
});
