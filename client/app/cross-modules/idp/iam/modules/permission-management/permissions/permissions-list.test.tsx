import { render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
vi.mock(
  "@blocks-idp/iam/hooks/use-grant-scope",
  () => import("@/test-utils/__mocks__/grant-scope.mock"),
);

// blocks-kit's theme store reads matchMedia at import time, which jsdom does not provide.
vi.stubGlobal("matchMedia", (query: string) => ({
  matches: false,
  media: query,
  onchange: null,
  addListener: vi.fn(),
  removeListener: vi.fn(),
  addEventListener: vi.fn(),
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn(),
}));

vi.stubGlobal(
  "ResizeObserver",
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
);

// See the mock for why the tooltip barrel cannot be imported under jsdom.
vi.mock(
  "@/components/ui-kits/tooltip/tooltip",
  () => import("@/test-utils/__mocks__/tooltip.mock"),
);

const navigate = vi.fn();

vi.mock("react-router", () => ({
  useNavigate: () => navigate,
  Link: ({ to, children }: { to: string; children: React.ReactNode }) => (
    <a href={to} data-testid="edit-link">
      {children}
    </a>
  ),
}));

vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (path: string) => `/scoped/${path}`,
}));

const successToast = vi.fn();
const errorToast = vi.fn();
vi.mock("@/hooks/use-toast", () => ({
  showSuccessToast: (...a: unknown[]) => successToast(...a),
  showErrorToast: (...a: unknown[]) => errorToast(...a),
  toast: vi.fn(),
}));

// ArchiveAction now previews the archive's blast radius. These list tests are about the list, not
// the preview, so it is stubbed to "loaded, nothing affected" -- the shape that yields a plain
// one-click confirm with no consent checkbox, exactly as before impact counts existed.
const impactData = { value: undefined as unknown, isLoading: false, isError: false };
vi.mock("@blocks-idp/iam/hooks/use-archive-impact", () => ({
  useRoleArchiveImpact: () => ({
    data: impactData.value,
    isLoading: impactData.isLoading,
    isError: impactData.isError,
  }),
  usePermissionArchiveImpact: () => ({
    data: impactData.value,
    isLoading: impactData.isLoading,
    isError: impactData.isError,
  }),
}));

const archivePermission = vi.fn();
const archivePending = { value: false, perCall: [] as boolean[] };
const useDeletePermissionSpy = vi.fn();
vi.mock("@blocks-idp/iam/hooks/use-permission", () => ({
  useDeletePermission: () => {
    useDeletePermissionSpy();
    // perCall gives each row its own pending value, which is the only way to tell a per-row hook
    // from one shared flag.
    const pending = archivePending.perCall.length
      ? (archivePending.perCall.shift() ?? false)
      : archivePending.value;
    return { mutateAsync: archivePermission, isPending: pending };
  },
}));

vi.mock("./permissions-filter-toolbar", () => ({
  usePermissionsSortQuaryParams: () => ({
    sortQueryParams: { property: "Name", isDescending: false },
    setSortQueryParams: vi.fn(),
  }),
}));

vi.mock("@/components/filter-toolbar", () => ({
  FilterControls: {
    SortHeader: ({ label }: { label: string }) => <span>{label}</span>,
  },
}));

import { PermissionsList } from "./permissions-list";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import {
  clearIamTransferSelection,
  IamTransferActions,
  iamTransferApi,
} from "@blocks-idp/iam/components/iam-transfer-actions";
import { grant, resetGrant } from "@/test-utils/__mocks__/grant-scope.mock";
import { IPermission, PermissionSeverityLevel } from "@blocks-idp/iam/models/permission";

const customPermission = {
  itemId: "perm-custom",
  name: "Manage Billing",
  type: 1,
  description: "",
  resource: "billing",
  resourceGroup: "finance",
  projectKey: "p1",
  tags: [],
  roles: ["admin", "owner"],
  dependentPermissions: [],
  isArchived: false,
  isBuiltIn: false,
  language: null,
  organizationIds: [],
  permissionSeverity: PermissionSeverityLevel.Critical,
} as IPermission;

const builtInPermission = {
  ...customPermission,
  itemId: "perm-builtin",
  name: "Read Users",
  resource: "users",
  roles: [],
  isBuiltIn: true,
  permissionSeverity: PermissionSeverityLevel.Low,
} as IPermission;

describe("PermissionsList", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("renders loading skeletons and no table while loading", () => {
    // C5. Asserting only "no table" would be satisfied by `return null`, so the skeleton itself and
    // its row count are pinned.
    const { container } = render(<PermissionsList permissions={[]} isLoading />);
    expect(container.querySelector("table")).toBeNull();
    expect(container.querySelectorAll(".animate-pulse")).toHaveLength(5);
  });

  it("shows the empty-state message for no permissions", () => {
    const { container } = render(<PermissionsList permissions={[]} isLoading={false} />);
    expect(screen.getByText("No permission found. Please create new permission.")).toBeTruthy();
    // No skeleton and no per-row actions on the empty state.
    expect(container.querySelectorAll(".animate-pulse")).toHaveLength(0);
    expect(screen.queryByRole("button", { name: /^Archive permission/ })).toBeNull();
  });

  it("renders permission rows with name, resource, source, severity and role count", () => {
    render(
      <PermissionsList permissions={[customPermission, builtInPermission]} isLoading={false} />,
    );
    expect(screen.getByText("Manage Billing")).toBeTruthy();
    expect(screen.getByText("Read Users")).toBeTruthy();
    expect(screen.getByText("billing")).toBeTruthy();
    // isBuiltIn column
    expect(screen.getByText("Custom")).toBeTruthy();
    expect(screen.getByText("Built In")).toBeTruthy();
    // severity badges
    expect(screen.getByText("Critical")).toBeTruthy();
    expect(screen.getByText("Low")).toBeTruthy();
    // roles count for the custom permission (2 roles)
    expect(screen.getByText("2 roles")).toBeTruthy();
  });

  it("only renders an edit link for custom (non built-in) permissions", () => {
    render(
      <PermissionsList permissions={[customPermission, builtInPermission]} isLoading={false} />,
    );
    const links = screen.getAllByTestId("edit-link");
    expect(links).toHaveLength(1);
    // Full equality, including the /scoped prefix. `toContain("perm-custom")` passed just as
    // happily when the link was hard-coded to the unscoped /app/iam route -- and the row click
    // that used to supply the scope no longer fires, because the actions cell stops propagation.
    expect(links[0].getAttribute("href")).toBe("/scoped/iam/permission-detail/perm-custom");
  });

  it("navigates to the permission detail page when a row is clicked", async () => {
    const user = userEvent.setup();
    render(<PermissionsList permissions={[customPermission]} isLoading={false} />);
    await user.click(screen.getByText("Manage Billing"));
    expect(navigate).toHaveBeenCalledWith("/scoped/iam/permission-detail/perm-custom");
  });

  it("renders an accessible card row and activates it with Enter and Space", async () => {
    const user = userEvent.setup();
    const { container } = render(
      <PermissionsList permissions={[customPermission]} isLoading={false} />,
    );
    const row = screen.getByRole("button", { name: "Open permission Manage Billing" });

    expect(row.getAttribute("tabindex")).toBe("0");
    expect(row.className).toContain("rounded-xl");
    expect(row.className).toContain("hover:border-primary/30");
    expect(container.querySelector("table")).toBeNull();

    row.focus();
    await user.keyboard("{Enter}");
    await user.keyboard(" ");
    expect(navigate).toHaveBeenCalledTimes(2);
  });

  it("uses Badge variants for source without hardcoded color overrides", () => {
    render(
      <PermissionsList permissions={[customPermission, builtInPermission]} isLoading={false} />,
    );
    expect(screen.getByText("Custom").className).toContain("bg-primary");
    expect(screen.getByText("Built In").className).toContain("bg-secondary");
    expect(screen.getByText("Custom").className).not.toContain("!bg-");
  });
});

describe("PermissionsList archive action", () => {
  const renderList = (permissions: IPermission[]) =>
    render(<PermissionsList permissions={permissions} isLoading={false} />);
  const trash = (name = "Manage Billing") =>
    screen.getByRole("button", { name: `Archive permission ${name}` });
  const BLOCKED_REASON = "Built-in permissions cannot be deleted.";

  beforeEach(() => {
    vi.clearAllMocks();
    resetGrant();
    archivePending.value = false;
    archivePermission.mockResolvedValue({ isSuccess: true });
  });

  it("explains a custom row's archive action to a caller who is not the system user", async () => {
    const user = userEvent.setup();
    grant.systemOnlyReason = "Only the system user can change this.";
    renderList([customPermission]);
    expect((trash() as HTMLButtonElement).getAttribute("aria-disabled")).toBe("true");
    await user.click(trash());
    expect(screen.getAllByText("Only the system user can change this.").length).toBeGreaterThan(0);
    expect(archivePermission).not.toHaveBeenCalled();
  });

  it("renders an archive action for every permission, built-in included", () => {
    // C8's unit-testable half. Archiving a custom permission requires the caller to be in the
    // default organization, but no client-side signal for that exists, so the action cannot be
    // hidden -- the rejection is what informs the user. The org-dependent behaviour is e2e-only.
    // Built-ins keep the button too, visibly inert rather than absent, so the reason is reachable.
    renderList([customPermission, builtInPermission]);
    expect(trash()).toBeTruthy();
    expect(trash("Read Users")).toBeTruthy();
  });

  it("marks the built-in row's archive action disabled without disabling the button", () => {
    renderList([builtInPermission]);
    const button = trash("Read Users") as HTMLButtonElement;
    // `disabled` would swallow the click the reason depends on, so only `aria-disabled` is set.
    expect(button.getAttribute("aria-disabled")).toBe("true");
    expect(button.disabled).toBe(false);
  });

  it("reveals the reason instead of the confirm dialog when a built-in row is clicked", async () => {
    const user = userEvent.setup();
    renderList([builtInPermission]);
    expect(screen.queryByText(BLOCKED_REASON)).toBeNull();
    await user.click(trash("Read Users"));
    // Radix renders the content once for sight and once for screen readers.
    expect(screen.getAllByText(BLOCKED_REASON).length).toBeGreaterThan(0);
    expect(screen.queryByText("Archive this permission?")).toBeNull();
    expect(archivePermission).not.toHaveBeenCalled();
  });

  it("does not open the row while explaining a built-in", async () => {
    const user = userEvent.setup();
    renderList([builtInPermission]);
    await user.click(trash("Read Users"));
    expect(navigate).not.toHaveBeenCalled();
  });

  it("still opens the confirm dialog for a custom permission", async () => {
    const user = userEvent.setup();
    renderList([customPermission, builtInPermission]);
    await user.click(trash());
    expect(screen.getByText("Archive this permission?")).toBeTruthy();
  });

  it("opens a confirm dialog without sending a request", async () => {
    // H4
    const user = userEvent.setup();
    renderList([customPermission]);
    await user.click(trash());
    expect(screen.getByText("Archive this permission?")).toBeTruthy();
    expect(archivePermission).not.toHaveBeenCalled();
  });

  it("cancels without sending a request", async () => {
    // H5
    const user = userEvent.setup();
    renderList([customPermission]);
    await user.click(trash());
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(archivePermission).not.toHaveBeenCalled();
  });

  it("keeps the open dialog targeted to the same permission when the list changes underneath", async () => {
    // See the roles-list counterpart: the row remounts and the confirmation closes, so Confirm can
    // never land on a permission the user did not choose.
    const other: IPermission = { ...customPermission, itemId: "perm-other", name: "Manage Users" };
    const user = userEvent.setup();
    const { rerender } = render(
      <PermissionsList permissions={[other, customPermission]} isLoading={false} />,
    );

    await user.click(trash("Manage Billing"));
    expect(screen.getByRole("dialog")).toBeTruthy();

    rerender(<PermissionsList permissions={[customPermission]} isLoading={false} />);

    expect(screen.getByRole("dialog")).toBeTruthy();
    expect(screen.getByText(/Manage Billing will be archived/)).toBeTruthy();
    expect(archivePermission).not.toHaveBeenCalled();
  });

  it("restores focus to the trash button after cancelling", async () => {
    // MINOR 1. Radix only returns focus if the button is the DialogTrigger; opening via a manual
    // setOpen leaves focus on the document body, which strands keyboard users mid-table.
    const user = userEvent.setup();
    renderList([customPermission]);
    const button = trash();

    await user.click(button);
    await user.click(screen.getByRole("button", { name: "Cancel" }));

    expect(document.activeElement).toBe(button);
  });

  it("does not disable one row's confirm button because another row is archiving", async () => {
    // C4 for permissions, mirroring the roles suite. The hook-call count alone would pass even if
    // every row read the same pending flag.
    archivePending.perCall = [true, false];
    const other: IPermission = { ...customPermission, itemId: "perm-other", name: "Manage Users" };
    const user = userEvent.setup();
    render(<PermissionsList permissions={[customPermission, other]} isLoading={false} />);

    await user.click(trash("Manage Users"));
    const confirm = screen.getByRole("button", { name: "Archive" }) as HTMLButtonElement;
    expect(confirm.disabled).toBe(false);
    expect(screen.queryByRole("button", { name: "Archiving..." })).toBeNull();
  });

  it("archives on confirm, toasts success and closes the dialog", async () => {
    // H1 in full: the call alone said nothing about what the user sees or whether the dialog goes.
    const user = userEvent.setup();
    renderList([customPermission]);
    await user.click(trash());
    await user.click(screen.getByRole("button", { name: "Archive" }));

    expect(archivePermission).toHaveBeenCalledWith(expect.objectContaining({ id: "perm-custom" }));
    expect(successToast).toHaveBeenCalled();
    expect(errorToast).not.toHaveBeenCalled();
    expect(screen.queryByText("Archive this permission?")).toBeNull();
  });

  it("never navigates from the trash button, the dialog or its cancel", async () => {
    // H6. This list's Edit is a bare Link and the row itself navigates, so the wrapper has to
    // stop propagation -- including for the portalled dialog's own buttons.
    const user = userEvent.setup();
    renderList([customPermission]);
    await user.click(trash());
    expect(navigate).not.toHaveBeenCalled();
    await user.click(screen.getByText("Archive this permission?"));
    expect(navigate).not.toHaveBeenCalled();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(navigate).not.toHaveBeenCalled();
  });

  it("gives every row its own archive mutation", () => {
    // C4, same reasoning as the roles list.
    useDeletePermissionSpy.mockClear();
    renderList([customPermission, builtInPermission]);
    expect(useDeletePermissionSpy).toHaveBeenCalledTimes(2);
  });

  it("shows the pending label while archiving", async () => {
    // C3
    archivePending.value = true;
    const user = userEvent.setup();
    renderList([customPermission]);
    await user.click(trash());
    expect(
      (screen.getByRole("button", { name: "Archiving..." }) as HTMLButtonElement).disabled,
    ).toBe(true);
  });

  it("renders no archive actions in the empty state", () => {
    // C5
    render(<PermissionsList permissions={[]} isLoading={false} />);
    expect(screen.getByText("No permission found. Please create new permission.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /^Archive permission/ })).toBeNull();
  });
});

/** The list under the layout header's Import and Export, as the Identity & Access layout shows them. */
const renderWithHeader = (list: React.ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <IamTransferActions />
      {list}
    </QueryClientProvider>,
  );

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

describe("PermissionsList export selection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetGrant();
    clearIamTransferSelection();
  });

  it("exports only the ticked permissions by itemId and clears the ticks after the export starts", async () => {
    const user = userEvent.setup();
    const start = vi
      .spyOn(iamTransferApi, "startExport")
      .mockResolvedValue({ jobId: "j1", status: "Queued" } as never);
    renderWithHeader(
      <PermissionsList permissions={[customPermission, builtInPermission]} isLoading={false} />,
    );

    // Built-in permissions are never exported, so they have no checkbox.
    expect(screen.queryByRole("checkbox", { name: "Select Read Users" })).toBeNull();
    await user.click(screen.getByRole("checkbox", { name: "Select Manage Billing" }));
    expect(navigate).not.toHaveBeenCalled();
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    await user.click(exportButton());

    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["perm-custom"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
    expect(
      screen.getByRole("checkbox", { name: "Select Manage Billing" }).getAttribute("aria-checked"),
    ).toBe("false");
  });
});

describe("PermissionsList access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <PermissionsList permissions={[customPermission]} isLoading={false} />
      </WithGrants>,
    );

  it("without permissions::manage there is no Edit or Archive", () => {
    renderAs(["permissions::view"]);
    expect(screen.queryByRole("button", { name: /^Edit permission/ })).toBeNull();
  });

  it("permissions::manage brings Edit", () => {
    renderAs(["permissions::view", "permissions::manage"]);
    expect(screen.getByRole("button", { name: /^Edit permission/ })).toBeTruthy();
  });
});
