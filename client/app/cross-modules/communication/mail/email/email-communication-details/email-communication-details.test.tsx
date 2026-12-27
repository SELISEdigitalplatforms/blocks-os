import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IEmailTemplate } from "@blocks-communication/mail/models/email";

const h = vi.hoisted(() => ({
  template: null as IEmailTemplate | null,
  isLoading: false,
  isFetching: false,
  configs: [] as { itemId: string; name: string }[],
  isConfigsLoading: false,
  isConfigsFetching: false,
  sendTestMail: vi.fn(),
  isSending: false,
  userDetails: { email: "me@acme.io" } as { email: string } | null,
  navigate: vi.fn(),
  toast: vi.fn(),
  showErrorToast: vi.fn(),
}));

vi.mock("@blocks-communication/mail/hooks/use-email-template", () => ({
  useGetEmailTemplate: () => ({
    isLoading: h.isLoading,
    isFetching: h.isFetching,
    data: h.template,
  }),
  useSendTestMail: () => ({ isPending: h.isSending, mutateAsync: h.sendTestMail }),
  useSaveMailTemplate: () => ({ isPending: false, mutateAsync: vi.fn() }),
}));
vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailSecretConfigs: () => ({
    isLoading: h.isConfigsLoading,
    isFetching: h.isConfigsFetching,
    data: { configurations: h.configs },
  }),
}));
// A single-org project (C13): no Organization field.
vi.mock("@blocks-communication/mail/hooks/use-email-organization", () => ({
  EMAIL_ORGANIZATION_PARAM: "emailOrg",
  useEmailOrganization: () => ({ isMultiOrgEnabled: false }),
  useOrganizationName: () => "Default organization",
}));
vi.mock("@seliseblocks/genesis-os/store", () => ({
  useUserStore: (selector?: (state: { userDetails: { email: string } | null }) => unknown) => {
    const state = { userDetails: h.userDetails };
    return selector ? selector(state) : state;
  },
}));
vi.mock("@blocks-localization/hooks/use-language-manager", () => ({
  useGetLanguages: () => ({ isLoading: false, data: { data: [] } }),
}));
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (p: string) => `/scoped/${p}`,
  usePathSegments: () => [],
}));
vi.mock("@/hooks/use-toast", () => ({
  toast: h.toast,
  showErrorToast: h.showErrorToast,
}));
vi.mock("react-router", async () => {
  const actual = await vi.importActual<typeof import("react-router")>("react-router");
  return { ...actual, useNavigate: () => h.navigate };
});

import { EmailCommunicationDetails } from "./email-communication-details";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const renderPage = (ui: React.ReactElement) => render(<MemoryRouter>{ui}</MemoryRouter>);

const template = (over: Partial<IEmailTemplate> = {}): IEmailTemplate =>
  ({
    itemId: "tpl-1",
    createdDate: "2024-01-01T10:00:00Z",
    lastUpdatedDate: "2024-02-01T10:00:00Z",
    createdBy: "",
    lastUpdatedBy: "",
    organizationId: "default",
    tags: [],
    mailConfigurationId: "conf-1",
    templateBody: "<p>Hello</p>",
    jsonContent: "",
    imageId: "",
    imageUrl: "",
    language: "en-US",
    name: "Welcome Email",
    templateSubject: "Welcome!",
    generatedBy: "",
    ...over,
  }) as IEmailTemplate;

describe("EmailCommunicationDetails", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.template = template();
    h.isLoading = false;
    h.isFetching = false;
    h.configs = [{ itemId: "conf-1", name: "Default SMTP" }];
    h.isConfigsLoading = false;
    h.isConfigsFetching = false;
    h.isSending = false;
    h.userDetails = { email: "me@acme.io" };
    h.sendTestMail.mockResolvedValue({ isSuccess: true });
  });

  it("shows the skeleton while the template is loading", () => {
    h.template = null;
    h.isLoading = true;
    const { container } = renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);
    expect(container.querySelector("iframe")).toBeNull();
  });

  it("renders template details once loaded", () => {
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);
    expect(screen.getByText("Welcome Email")).toBeTruthy();
    expect(screen.getByText("Welcome!")).toBeTruthy();
    expect(screen.getByText("Default SMTP")).toBeTruthy();
    expect(screen.getByText("Template preview")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "Welcome Email" })).toBeTruthy();
    expect(screen.getByTitle("Welcome Email preview").className).toContain("w-full");
    const previewGrid = screen.getByTitle("Welcome Email preview").closest(".grid");
    expect(previewGrid?.className).toContain("flex-none");
    expect(previewGrid?.className).toContain("grid-cols-[minmax(0,1.4fr)_minmax(10rem,0.8fr)]");
    expect(previewGrid?.className).not.toContain("grid-cols-1");
    expect(screen.getByTitle("Welcome Email preview").closest("section")?.className).toContain(
      "sm:min-h-152",
    );
    expect(screen.getByTitle("Welcome Email preview").closest("section")?.className).toContain(
      "border-r",
    );
  });

  it("calls the onBack handler when provided", async () => {
    const user = userEvent.setup();
    const onBack = vi.fn();
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} onBack={onBack} />);
    const buttons = screen.getAllByRole("button");
    await user.click(buttons[0]);
    expect(onBack).toHaveBeenCalledTimes(1);
    expect(h.navigate).not.toHaveBeenCalled();
  });

  it("navigates back when no onBack handler is given", async () => {
    const user = userEvent.setup();
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);
    const buttons = screen.getAllByRole("button");
    await user.click(buttons[0]);
    expect(h.navigate).toHaveBeenCalledWith(-1);
  });

  it("navigates to the edit route from the template Edit button", async () => {
    const user = userEvent.setup();
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);
    const editButtons = screen.getAllByRole("button", { name: /Edit/i });
    await user.click(editButtons[0]);
    expect(h.navigate).toHaveBeenCalledWith("/scoped/email-management/communications/tpl-1/edit");
  });

  it("sends a test email and shows a success toast", async () => {
    const user = userEvent.setup();
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);

    await user.click(screen.getByRole("button", { name: /Send test Email/i }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Send" }));

    await waitFor(() =>
      expect(h.sendTestMail).toHaveBeenCalledWith({
        to: "me@acme.io",
        purpose: "Welcome Email",
        language: "en-US",
        templateId: "tpl-1",
      }),
    );
    expect(h.toast).toHaveBeenCalledWith(
      expect.objectContaining({ variant: "success", description: "Sent test email successfully" }),
    );
  });

  it("shows an error toast when the send is unsuccessful", async () => {
    const user = userEvent.setup();
    h.sendTestMail.mockResolvedValue({ isSuccess: false, errors: { code: "x" } });
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);

    await user.click(screen.getByRole("button", { name: /Send test Email/i }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Send" }));

    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalled());
  });

  it("shows an error toast when the send throws", async () => {
    const user = userEvent.setup();
    h.sendTestMail.mockRejectedValue(new Error("network"));
    renderPage(<EmailCommunicationDetails params={{ id: "tpl-1" }} />);

    await user.click(screen.getByRole("button", { name: /Send test Email/i }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Send" }));

    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalled());
  });
});

describe("EmailCommunicationDetails, Send test Email (SPEC38 §4, H13)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.template = template();
    h.isLoading = false;
    h.isFetching = false;
    h.configs = [{ itemId: "conf-1", name: "Default SMTP" }];
    h.userDetails = { email: "me@acme.io" };
  });

  it("is not offered with Edit templates alone", () => {
    renderPage(
      <WithGrants grants={["email-management::view", "email-management::manage"]}>
        <EmailCommunicationDetails params={{ id: "tpl-1" }} />
      </WithGrants>,
    );
    expect(screen.queryByRole("button", { name: /Send test Email/i })).toBeNull();
  });

  it("is offered with email-management::send-any", () => {
    renderPage(
      <WithGrants grants={["email-management::view", "email-management::send-any"]}>
        <EmailCommunicationDetails params={{ id: "tpl-1" }} />
      </WithGrants>,
    );
    expect(screen.getByRole("button", { name: /Send test Email/i })).toBeTruthy();
  });
});
