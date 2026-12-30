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
  setRoles: vi.fn(),
  addPermission: vi.fn(),
  inIam: new Set<string>(),
  canPutOnRole: true,
  systemOnly: undefined as string | undefined,
  orgs: [{ itemId: "org-a", name: "Sales org" }] as { itemId: string; name: string }[],
}));

vi.mock("@/modules/logic/function-app/services/function-access.service", () => ({
  ACCESS_PAGE_SIZE: 20,
  functionAccessService: { getPanel: h.getPanel, searchRoles: h.searchRoles },
}));
vi.mock("@blocks-idp/iam/services/role.service", () => ({ roleService: { setRoles: h.setRoles } }));
vi.mock("@blocks-idp/iam/services/permission.service", () => ({
  permissionService: {
    addPermission: h.addPermission,
    getPermissions: async ({ filter }: { filter: { resources: string[] } }) => ({
      data: filter.resources
        .filter((resource) => h.inIam.has(resource))
        .map((resource) => ({
          resource,
          description: `Call the function "orders"`,
          isArchived: false,
        })),
    }),
  },
}));
vi.mock("@/modules/logic/workflow/services/iam.service", () => ({
  iamService: { getOrganizations: async () => ({ organizations: h.orgs }) },
}));
vi.mock("@blocks-idp/iam/hooks/use-grant-scope", () => ({
  useGrantScope: () => ({ canPutOnRole: () => h.canPutOnRole, roleEditBlock: () => undefined }),
  useSystemOnlyReason: () => h.systemOnly,
}));
vi.mock("@/modules/logic/hooks/use-debounce", () => ({ useDebounce: <T,>(value: T) => value }));

import { WhoCanCall } from "@/modules/logic/function-app/components/settings-editor/who-can-call/who-can-call-panel";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { forgetResources } from "@/modules/logic/function-app/hooks/use-function-permission";

const RESOURCE = "fn::orders::k3f9x2ab";
const OLD_NAME = "fn::orders::call";
const NEW_NAME = /^fn::orders::[a-z0-9]{8}$/;
const CREATE_FAILED = "IAM did not create the permission. Try again.";
const NO_RIGHTS_TEXT = "You can’t create IAM permissions.";
const SYSTEM_ONLY = "System only";
const PRIVATE = "Restricted";
const STATUS = "access-status";
const ADD_ROLE = "Add a role…";
const FINANCE = /Finance/;
const EXPANDED = "aria-expanded";
const ROLES_CHIPS = "roles-chips";
const REMOVE_ADMIN = "Remove Admin";
const PERMISSION_ID = "perm-default";
const NOT_IN_IAM = "Permission not in IAM yet";
const DUPLICATE = { isSuccess: false, errors: { Resource: "Resource_Already_Exists" } };

const panel = (over: Partial<IFunctionAccessPanel> = {}): IFunctionAccessPanel => ({
  resource: RESOURCE,
  organizationId: "default",
  registered: true,
  archived: false,
  permissionId: PERMISSION_ID,
  rolesWithAccess: [{ slug: "admin", name: "Admin", hasAccess: true }],
  rolesWithAccessTotal: 1,
  roleTotal: 148,
  ...over,
});

let saved: IFunctionSettings = {};

const Harness = ({ initial }: Readonly<{ initial: IFunctionSettings }>) => {
  const [settings, setSettings] = useState(initial);
  return (
    <WhoCanCall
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

const renderWith = (settings: IFunctionSettings) => {
  saved = settings;
  renderWithProviders(
    <MemoryRouter>
      <Harness initial={settings} />
    </MemoryRouter>,
  );
};

const createdNames = () =>
  h.addPermission.mock.calls.map(([payload]) => payload.resource as string);

describe("Who can call: Public / Private", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    forgetResources();
    h.inIam = new Set([RESOURCE]);
    h.canPutOnRole = true;
    h.systemOnly = undefined;
    h.orgs = [{ itemId: "org-a", name: "Sales org" }];
    h.getPanel.mockResolvedValue(panel());
    h.searchRoles.mockResolvedValue({
      items: [{ slug: "finance", name: "Finance", hasAccess: false }],
      total: 1,
      page: 0,
      pageSize: 20,
    });
    h.setRoles.mockResolvedValue({ success: true });
    h.addPermission.mockResolvedValue({ isSuccess: true, itemId: "p1" });
  });

  it("creates the permission when the user switches to Private and saves its name", async () => {
    renderWith({ visibility: "public" });
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    await waitFor(() => expect(saved.access?.resource).toMatch(NEW_NAME));
    expect(saved.visibility).toBe("private");
    expect(h.addPermission).toHaveBeenCalledWith({
      name: saved.access?.resource,
      type: 1,
      description: 'Call the function "orders"',
      resource: saved.access?.resource,
      resourceGroup: "fn",
      tags: [],
      dependentPermissions: [],
      isBuiltIn: false,
      permissionSeverity: 0,
    });
  });

  it("offers three options with plain help text; Signed-in creates no permission and keeps the name", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    expect(screen.getByRole("button", { name: "Public" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Restricted" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Signed-in" }));
    await waitFor(() => expect(saved.visibility).toBe("signed-in"));
    expect(saved.access).toEqual({ resource: RESOURCE });
    expect(h.addPermission).not.toHaveBeenCalled();
    expect(screen.getByText(/Any signed-in caller with a valid token/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Restricted" }));
    await waitFor(() => expect(saved.visibility).toBe("private"));
    expect(h.addPermission).not.toHaveBeenCalled();
  });

  it("picks a new name when IAM already has one, and stops after 3 tries", async () => {
    h.addPermission
      .mockResolvedValueOnce(DUPLICATE)
      .mockRejectedValueOnce({ status: 400, errors: DUPLICATE.errors });
    renderWith({ visibility: "public" });
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    await waitFor(() => expect(saved.access?.resource).toBeDefined());
    const names = createdNames();
    expect(names).toHaveLength(3);
    expect(new Set(names).size).toBe(3);
    expect(saved.access?.resource).toBe(names[2]);
  });

  it("shows Retry when the create fails, keeps Private without a name, and Retry saves it", async () => {
    h.addPermission.mockRejectedValueOnce(new Error("network"));
    renderWith({ visibility: "public" });
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    expect(await screen.findByText(CREATE_FAILED)).toBeVisible();
    expect(screen.getByTestId(STATUS)).toHaveTextContent(NOT_IN_IAM);
    expect(saved).toEqual({ visibility: "private", access: undefined });
    expect(screen.queryByTestId("private-blocked")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(saved.access?.resource).toMatch(NEW_NAME));
  });

  it("never writes when a page is only viewed", async () => {
    renderWith({ visibility: "private" });
    expect(await screen.findByTestId(STATUS)).toHaveTextContent(NOT_IN_IAM);
    expect(screen.getByRole("button", { name: "Create" })).toBeVisible();
    expect(h.addPermission).not.toHaveBeenCalled();
    expect(saved).toEqual({ visibility: "private" });
  });

  it("goes back to Private with the same permission after Public in the same session", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    fireEvent.click(screen.getByRole("button", { name: "Public" }));
    expect(saved).toEqual({ visibility: "public", access: { resource: RESOURCE } });
    expect(screen.getByTestId("public-keeps-permission")).toHaveTextContent(RESOURCE);
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    expect(saved.access).toEqual({ resource: RESOURCE });
    expect(h.addPermission).not.toHaveBeenCalled();
  });

  it("keeps old access rules on view and offers Create permission", async () => {
    const rules = { roles: ["admin"] };
    renderWith({ visibility: "private", access: rules });
    expect(await screen.findByTestId("legacy-rules")).toHaveTextContent(
      "Uses old access rules; the migration moves them.",
    );
    expect(saved.access).toEqual(rules);
    fireEvent.click(screen.getByRole("button", { name: "Create permission" }));
    await waitFor(() => expect(saved.access?.resource).toMatch(NEW_NAME));
  });

  it("Retry for a saved name IAM lacks creates that same name", async () => {
    h.inIam = new Set();
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent(NOT_IN_IAM));
    fireEvent.click(screen.getByRole("button", { name: "Create" }));
    await waitFor(() => expect(createdNames()).toEqual([RESOURCE]));
  });

  it("keeps the name when a public function is saved, and Private reuses it without a create call", async () => {
    renderWith({ visibility: "public", access: { resource: RESOURCE } });
    expect(screen.getByTestId("public-keeps-permission")).toHaveTextContent(RESOURCE);
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    expect(saved).toEqual({ visibility: "private", access: { resource: RESOURCE } });
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("In IAM"));
    expect(h.addPermission).not.toHaveBeenCalled();
  });

  it("offers Create for the kept name when IAM no longer has it after Public to Private", async () => {
    h.inIam = new Set();
    renderWith({ visibility: "public", access: { resource: RESOURCE } });
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent(NOT_IN_IAM));
    expect(h.addPermission).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Create" }));
    await waitFor(() => expect(createdNames()).toEqual([RESOURCE]));
  });

  it.each([401, 403])(
    "shows the no-rights text, no Retry, when IAM refuses the create with %i",
    async (status) => {
      h.addPermission.mockRejectedValue({ status, errors: {} });
      renderWith({ visibility: "public" });
      fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
      expect(await screen.findByTestId("permission-read-only")).toHaveTextContent(NO_RIGHTS_TEXT);
      expect(screen.queryByRole("button", { name: "Retry" })).toBeNull();
      expect(screen.queryByText(CREATE_FAILED)).toBeNull();
    },
  );

  it("keeps Retry for a server error (5xx) on the create", async () => {
    h.addPermission.mockRejectedValueOnce({ status: 503, errors: {} });
    renderWith({ visibility: "public" });
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    expect(await screen.findByText(CREATE_FAILED)).toBeVisible();
    expect(screen.getByRole("button", { name: "Retry" })).toBeVisible();
  });

  it("disables Private up front, with the reason, when the user lacks IAM rights and no name is kept", async () => {
    h.systemOnly = SYSTEM_ONLY;
    renderWith({ visibility: "public" });
    const privateButton = screen.getByRole("button", { name: PRIVATE });
    expect(privateButton).toBeDisabled();
    expect(privateButton).toHaveAttribute("title", expect.stringContaining(NO_RIGHTS_TEXT));
    expect(screen.getByTestId("private-blocked")).toBeVisible();
  });

  it("lets a user without IAM rights go back to Private when the name is kept", async () => {
    h.systemOnly = SYSTEM_ONLY;
    renderWith({ visibility: "public", access: { resource: RESOURCE } });
    expect(screen.getByRole("button", { name: PRIVATE })).toBeEnabled();
    fireEvent.click(screen.getByRole("button", { name: PRIVATE }));
    expect(saved).toEqual({ visibility: "private", access: { resource: RESOURCE } });
  });

  it("shows the no-rights text for a Private function without a permission when the user lacks IAM rights", async () => {
    h.systemOnly = SYSTEM_ONLY;
    renderWith({ visibility: "private" });
    expect(await screen.findByTestId("permission-read-only")).toHaveTextContent(NO_RIGHTS_TEXT);
    expect(h.addPermission).not.toHaveBeenCalled();
  });

  it("shows the permission in IAM with its roles; an old fn::<id>::call name works the same", async () => {
    h.inIam = new Set([OLD_NAME]);
    h.getPanel.mockResolvedValue(panel({ resource: OLD_NAME }));
    renderWith({ visibility: "private", access: { resource: OLD_NAME } });
    await waitFor(() => expect(screen.getByTestId(STATUS)).toHaveTextContent("In IAM"));
    expect(screen.getByTestId("permission-name")).toHaveTextContent(OLD_NAME);
    expect(await screen.findByTestId(ROLES_CHIPS)).toHaveTextContent("Admin");
  });

  it("adds a role found by search through IAM's role assign", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    fireEvent.change(screen.getByRole("combobox", { name: ADD_ROLE }), {
      target: { value: "fin" },
    });
    fireEvent.click(await screen.findByRole("option", { name: FINANCE }));
    await waitFor(() =>
      expect(h.setRoles).toHaveBeenCalledWith({
        slug: "finance",
        organizationId: "default",
        addPermissions: [PERMISSION_ID],
        removePermissions: [],
      }),
    );
  });

  it("without roles::manage the roles show but cannot be changed (SPEC37 Appendix B)", async () => {
    saved = { visibility: "private", access: { resource: RESOURCE } };
    renderWithProviders(
      <WithGrants grants={["functions::view", "functions::manage", "permissions::manage"]}>
        <MemoryRouter>
          <Harness initial={saved} />
        </MemoryRouter>
      </WithGrants>,
    );
    expect(await screen.findByTestId(ROLES_CHIPS)).toHaveTextContent("Admin");
    expect(screen.getByRole("combobox", { name: ADD_ROLE })).toBeDisabled();
    expect(screen.getByTestId("roles-read-only")).toBeInTheDocument();
  });

  it("lists the available roles when the field is focused, before any typing", async () => {
    h.searchRoles.mockResolvedValue({
      items: [
        { slug: "admin", name: "Admin", hasAccess: true },
        { slug: "finance", name: "Finance", hasAccess: false },
      ],
      total: 2,
      page: 0,
      pageSize: 20,
    });
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    const box = screen.getByRole("combobox", { name: ADD_ROLE });
    expect(box).toHaveAttribute(EXPANDED, "false");
    fireEvent.focus(box);
    expect(await screen.findByRole("option", { name: FINANCE })).toBeVisible();
    expect(box).toHaveAttribute(EXPANDED, "true");
    expect(h.searchRoles).toHaveBeenCalledWith(expect.objectContaining({ search: "", page: 0 }));
    expect(screen.getByRole("option", { name: /Admin/ })).toHaveAttribute("aria-disabled", "true");
  });

  it("picks a role with the arrow keys and Enter, skipping roles that already have access", async () => {
    h.searchRoles.mockResolvedValue({
      items: [
        { slug: "admin", name: "Admin", hasAccess: true },
        { slug: "finance", name: "Finance", hasAccess: false },
      ],
      total: 2,
      page: 0,
      pageSize: 20,
    });
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    const box = screen.getByRole("combobox", { name: ADD_ROLE });
    fireEvent.focus(box);
    await screen.findByRole("option", { name: FINANCE });
    fireEvent.keyDown(box, { key: "ArrowDown" });
    expect(box).toHaveAttribute(
      "aria-activedescendant",
      screen.getByRole("option", { name: FINANCE }).id,
    );
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() =>
      expect(h.setRoles).toHaveBeenCalledWith({
        slug: "finance",
        organizationId: "default",
        addPermissions: [PERMISSION_ID],
        removePermissions: [],
      }),
    );
  });

  it("closes the role list on Escape and never adds a role that already has access", async () => {
    h.searchRoles.mockResolvedValue({
      items: [{ slug: "admin", name: "Admin", hasAccess: true }],
      total: 1,
      page: 0,
      pageSize: 20,
    });
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    const box = screen.getByRole("combobox", { name: ADD_ROLE });
    fireEvent.focus(box);
    fireEvent.click(await screen.findByRole("option", { name: /Admin/ }));
    expect(h.setRoles).not.toHaveBeenCalled();
    fireEvent.keyDown(box, { key: "Escape" });
    expect(box).toHaveAttribute(EXPANDED, "false");
  });

  it("removes a role through IAM's role assign", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    fireEvent.click(await screen.findByRole("button", { name: REMOVE_ADMIN }));
    await waitFor(() =>
      expect(h.setRoles).toHaveBeenCalledWith({
        slug: "admin",
        organizationId: "default",
        addPermissions: [],
        removePermissions: [PERMISSION_ID],
      }),
    );
  });

  it("turns the roles read-only when IAM refuses the change (no role right)", async () => {
    h.setRoles.mockRejectedValue({ status: 403, errors: {} });
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    fireEvent.click(await screen.findByRole("button", { name: REMOVE_ADMIN }));
    expect(await screen.findByTestId("roles-read-only")).toHaveTextContent(
      "changing roles needs IAM role rights",
    );
  });

  it("reads another organization's roles when the organization changes", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    fireEvent.change(await screen.findByLabelText("Organization"), { target: { value: "org-a" } });
    await waitFor(() => expect(h.getPanel).toHaveBeenCalledWith("orders", "org-a"));
  });

  it("hides the organization picker when the project has only the default organization", async () => {
    h.orgs = [];
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    await screen.findByTestId(ROLES_CHIPS);
    expect(screen.queryByLabelText("Organization")).toBeNull();
    expect(h.getPanel).toHaveBeenCalledWith("orders", "default");
  });

  it("shows the organization picker when the project has more organizations", async () => {
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    expect(await screen.findByLabelText("Organization")).toBeInTheDocument();
  });

  it("shows an empty state when no role has access", async () => {
    h.getPanel.mockResolvedValue(panel({ rolesWithAccess: [], rolesWithAccessTotal: 0 }));
    renderWith({ visibility: "private", access: { resource: RESOURCE } });
    expect(await screen.findByText("No role has access yet.")).toBeInTheDocument();
  });
});
