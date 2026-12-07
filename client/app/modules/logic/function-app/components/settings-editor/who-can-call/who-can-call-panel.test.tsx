import { useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { IFunctionAccessPanel } from "@/modules/logic/function-app/types/function-access.types";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const h = vi.hoisted(() => ({
  getPanel: vi.fn(),
  searchRoles: vi.fn(),
  searchUsers: vi.fn(),
  setRoles: vi.fn(),
  canPutOnRole: true,
}));

vi.mock("@/modules/logic/function-app/services/function-access.service", () => ({
  ACCESS_PAGE_SIZE: 20,
  functionAccessService: { getPanel: h.getPanel, searchRoles: h.searchRoles, searchUsers: h.searchUsers },
}));
vi.mock("@blocks-idp/iam/services/role.service", () => ({ roleService: { setRoles: h.setRoles } }));
vi.mock("@/modules/logic/workflow/services/iam.service", () => ({
  iamService: { getOrganizations: async () => ({ organizations: [{ itemId: "org-a", name: "Sales org" }] }) },
}));
vi.mock("@blocks-idp/iam/hooks/use-grant-scope", () => ({
  useGrantScope: () => ({ canPutOnRole: () => h.canPutOnRole, roleEditBlock: () => undefined }),
}));
vi.mock("@/modules/logic/hooks/use-debounce", () => ({ useDebounce: <T,>(value: T) => value }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

import { WhoCanCallPanel } from "@/modules/logic/function-app/components/settings-editor/who-can-call/who-can-call-panel";

const RESOURCE = "fn::orders::create";
const STATUS = "access-status";
const ROLES_COUNT = "roles-count";
const REMOVE_ADMIN = "Remove Admin";
const PERMISSION_ID = "perm-default";

const panel = (over: Partial<IFunctionAccessPanel> = {}): IFunctionAccessPanel => ({
  resource: RESOURCE,
  organizationId: "default",
  registered: true,
  archived: false,
  permissionId: PERMISSION_ID,
  rolesWithAccess: [{ slug: "admin", name: "Admin", hasAccess: true }],
  rolesWithAccessTotal: 1,
  roleTotal: 148,
  directUserTotal: 1,
  ...over,
});

let saved: IFunctionSettings = {};

const Harness = ({ initial }: Readonly<{ initial: IFunctionSettings }>) => {
  const [settings, setSettings] = useState(initial);
  return (
    <WhoCanCallPanel
      functionId="orders"
      settings={settings}
      onChange={(patch) =>
        setSettings((current) => {
          saved = { ...current, ...patch };
          return saved;
        })
      }
    />
  );
};

const renderPanel = (resource = RESOURCE) => {
  saved = { visibility: "private", access: { resource } };
  renderWithProviders(
    <MemoryRouter>
      <Harness initial={saved} />
    </MemoryRouter>,
  );
};

describe("Who can call: users with a permission", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.canPutOnRole = true;
    h.getPanel.mockResolvedValue(panel());
    h.searchRoles.mockResolvedValue({ items: [{ slug: "finance", name: "Finance", hasAccess: false }], total: 1, page: 0, pageSize: 20 });
    h.searchUsers.mockResolvedValue({ items: [{ id: "u1", name: "Rahim Uddin", email: "rahim@example.com" }], total: 1, page: 0, pageSize: 20 });
    h.setRoles.mockResolvedValue({ success: true });
  });

  it("shows the live permission, the roles with access as chips, the counts and who can call now", async () => {
    renderPanel();
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("Live in IAM"));
    expect(screen.getByTestId(ROLES_COUNT)).toHaveTextContent("1 of 148 roles in this organization have access.");
    expect(screen.getByRole("button", { name: REMOVE_ADMIN })).toBeEnabled();
    expect(screen.getByTestId("users-count")).toHaveTextContent("1 users have it directly");
    await waitFor(() => expect(screen.getByTestId("callers-summary")).toHaveTextContent("1 roles (Admin) · 1 users direct (Rahim Uddin)"));
  });

  it("says the permission will be created while the server does not have the saved name yet", async () => {
    h.getPanel.mockResolvedValue(panel({ resource: "fn::old::name" }));
    renderPanel();
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("Will be created in IAM on Save"));
    expect(screen.queryByTestId(ROLES_COUNT)).toBeNull();
  });

  it("shows an archived permission as coming back on Save", async () => {
    h.getPanel.mockResolvedValue(panel({ archived: true, registered: false }));
    renderPanel();
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("Archived in IAM"));
  });

  it("shows that IAM could not be read", async () => {
    h.getPanel.mockRejectedValue(new Error("down"));
    renderPanel();
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("Could not read IAM"));
  });

  it("adds a role found by search through IAM's role assign, in the chosen organization", async () => {
    renderPanel();
    await screen.findByTestId(ROLES_COUNT);
    fireEvent.change(screen.getByLabelText("Add role: search roles"), { target: { value: "fin" } });
    fireEvent.click(await screen.findByRole("button", { name: /Finance/ }));
    await waitFor(() =>
      expect(h.setRoles).toHaveBeenCalledWith({ slug: "finance", organizationId: "default", addPermissions: [PERMISSION_ID], removePermissions: [] }),
    );
    expect(h.searchRoles).toHaveBeenCalledWith({ functionId: "orders", organizationId: "default", search: "fin", page: 0 });
  });

  it("removes a role through IAM's role assign", async () => {
    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: REMOVE_ADMIN }));
    await waitFor(() =>
      expect(h.setRoles).toHaveBeenCalledWith({ slug: "admin", organizationId: "default", addPermissions: [], removePermissions: [PERMISSION_ID] }),
    );
  });

  it("turns read-only with the reason when IAM refuses the change (no role right)", async () => {
    h.setRoles.mockRejectedValue({ status: 403, errors: {} });
    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: REMOVE_ADMIN }));
    expect(await screen.findByTestId("roles-read-only")).toHaveTextContent("changing roles needs IAM role rights");
    expect(screen.getByRole("button", { name: REMOVE_ADMIN })).toBeDisabled();
  });

  it("is read-only before any call when the grant scope says the caller may not put this permission on a role", async () => {
    h.canPutOnRole = false;
    renderPanel();
    expect(await screen.findByTestId("roles-read-only")).toBeVisible();
    expect(screen.getByLabelText("Add role: search roles")).toBeDisabled();
  });

  it("asks for another organization's roles and users when the organization changes", async () => {
    renderPanel();
    await screen.findByTestId(ROLES_COUNT);
    fireEvent.change(await screen.findByLabelText("Organization"), { target: { value: "org-a" } });
    await waitFor(() => expect(h.getPanel).toHaveBeenCalledWith("orders", "org-a"));
  });

  it("searches direct users on the server", async () => {
    renderPanel();
    await screen.findByTestId("users-count");
    fireEvent.change(screen.getByLabelText("Search users"), { target: { value: "rah" } });
    await waitFor(() => expect(h.searchUsers).toHaveBeenCalledWith({ functionId: "orders", organizationId: "default", search: "rah", page: 0 }));
  });

  it("saves a new resource name only when the field is left, and never a blank one", async () => {
    renderPanel();
    const field = await screen.findByLabelText("Permission (IAM resource)");
    fireEvent.change(field, { target: { value: "  " } });
    fireEvent.blur(field);
    expect(screen.getByText("Enter a permission name.")).toBeVisible();
    expect(saved.access?.resource).toBe(RESOURCE);
    fireEvent.change(field, { target: { value: "fn::orders::place" } });
    expect(saved.access?.resource).toBe(RESOURCE);
    fireEvent.blur(field);
    expect(saved.access).toEqual({ resource: "fn::orders::place" });
  });
});
