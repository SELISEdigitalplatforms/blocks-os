import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { MemoryRouter } from "react-router";

const h = vi.hoisted(() => ({
  navigate: vi.fn(),
  mutateAsync: vi.fn(),
  isPending: false,
  showError: vi.fn(),
  showSuccess: vi.fn(),
}));

vi.mock("react-router", async (importOriginal) => {
  const actual = await importOriginal<typeof import("react-router")>();
  return { ...actual, useNavigate: () => h.navigate };
});
vi.mock("@blocks-idp/iam/hooks/use-user", () => ({
  useRevokeAccess: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: (a: unknown) => h.showError(a),
  showSuccessToast: (a: unknown) => h.showSuccess(a),
}));
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (segment: string) => `/base/${segment}`,
}));
vi.mock("./organization-users-filter-toolbar", () => ({
  useOrganizationUsersSortQueryParams: () => ({
    sortQueryParams: { property: "FirstName", isDescending: false },
    setSortQueryParams: vi.fn(),
  }),
}));
vi.mock("@/components/filter-toolbar", () => ({
  FilterControls: { SortHeader: ({ label }: { label: string }) => <span>{label}</span> },
}));

import { OrganizationUsersTable } from "./organization-users-table";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const user = (over: Record<string, unknown> = {}) =>
  ({
    itemId: "u1",
    firstName: "Ada",
    lastName: "Lovelace",
    email: "ada@example.com",
    active: true,
    lastLoggedInTime: "",
    ...over,
  }) as unknown as Parameters<typeof OrganizationUsersTable>[0]["users"][number];

const renderTable = (props: Partial<Parameters<typeof OrganizationUsersTable>[0]> = {}) =>
  render(
    <MemoryRouter>
      <OrganizationUsersTable
        users={props.users ?? [user()]}
        isLoading={props.isLoading ?? false}
        organizationId={props.organizationId ?? "org-1"}
        projectKey={props.projectKey ?? "p1"}
      />
    </MemoryRouter>,
  );

beforeEach(() => {
  vi.clearAllMocks();
  h.isPending = false;
});

describe("OrganizationUsersTable", () => {
  it("renders a row per user with name and status", () => {
    renderTable({
      users: [user({ itemId: "u1", firstName: "Ada", lastName: "Lovelace", active: true })],
    });
    expect(screen.getByText("Ada Lovelace")).toBeTruthy();
    expect(screen.getByText("Active")).toBeTruthy();
  });

  it("names a member with no first or last name after their email", () => {
    renderTable({
      users: [user({ firstName: null, lastName: null, email: "john.doe@yopmail.com" })],
    });
    expect(screen.getByText("john.doe")).toBeTruthy();
    expect(screen.getByText("J")).toBeTruthy();
  });

  it("falls back to placeholders when a member has neither a name nor an email", () => {
    renderTable({ users: [user({ firstName: null, lastName: null, email: null })] });
    expect(screen.getByText("-")).toBeTruthy();
    expect(screen.getByText("?")).toBeTruthy();
  });

  it("keeps the desktop grid aligned when a member has no email", () => {
    const { container: withEmail } = renderTable({ users: [user()] });
    const withEmailCells = withEmail.querySelectorAll(".md\\:grid > *").length;
    const { container: withoutEmail } = renderTable({ users: [user({ email: null })] });
    const withoutEmailCells = withoutEmail.querySelectorAll(".md\\:grid > *").length;
    expect(withoutEmailCells).toBe(withEmailCells);
  });

  it("shows the empty state when there are no users", () => {
    renderTable({ users: [] });
    expect(screen.getByText("No users found.")).toBeTruthy();
  });

  it("navigates to the user detail when a row is clicked", () => {
    renderTable({ users: [user({ itemId: "u9" })] });
    fireEvent.click(screen.getByText("Ada Lovelace"));
    expect(h.navigate).toHaveBeenCalledWith("/base/iam/user-detail/u9");
  });

  it("opens the revoke dialog and confirms the revoke", async () => {
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
    renderTable({ users: [user()] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({ organizationId: "org-1", notifyUser: true }),
    );
    await waitFor(() => expect(h.showSuccess).toHaveBeenCalled());
  });

  it("lets a 61 letter name in the revoke text wrap at any letter, in full (os#640)", async () => {
    const lastName = "Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";
    renderTable({ users: [user({ firstName: "Ada", lastName })] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    const description = screen.getByText(/^Are you sure you want to revoke/);
    expect(description.textContent).toContain(`"Ada ${lastName}"`);
    expect(description.className).toContain("wrap-anywhere");
    expect(description.className).not.toContain("break-words");
    expect(description.className).not.toContain("wrap-break-word");
  });

  it("sends notifyUser false when the notify checkbox is unchecked", async () => {
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
    renderTable({ users: [user()] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    const checkbox = screen.getByRole("checkbox", { name: "Notify user by email" });
    expect(checkbox.getAttribute("data-state")).toBe("checked");
    fireEvent.click(checkbox);
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({ organizationId: "org-1", notifyUser: false }),
    );
  });

  it("renders the loading skeleton while loading", () => {
    const { container } = renderTable({ isLoading: true });
    expect(container.querySelectorAll(".rounded-xl").length).toBeGreaterThan(0);
    expect(screen.queryByText("Ada Lovelace")).toBeNull();
  });

  it("navigates when a row receives an Enter keypress", () => {
    renderTable({ users: [user({ itemId: "uk" })] });
    fireEvent.keyDown(screen.getByText("Ada Lovelace").closest('[role="button"]')!, {
      key: "Enter",
    });
    expect(h.navigate).toHaveBeenCalledWith("/base/iam/user-detail/uk");
  });

  it("shows an error toast when the revoke response is not successful", async () => {
    h.mutateAsync.mockResolvedValue({ isSuccess: false, errors: { m: "no" } });
    renderTable({ users: [user()] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    await waitFor(() => expect(h.showError).toHaveBeenCalledWith({ errors: { m: "no" } }));
    expect(h.showSuccess).not.toHaveBeenCalled();
  });

  it("shows an error toast when the revoke mutation throws", async () => {
    h.mutateAsync.mockRejectedValue({ errors: "boom" });
    renderTable({ users: [user()] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    await waitFor(() => expect(h.showError).toHaveBeenCalledWith({ errors: "boom" }));
  });

  it("closes the revoke dialog when cancel is clicked", async () => {
    renderTable({ users: [user()] });
    fireEvent.click(screen.getAllByLabelText("Revoke from organization")[0]);
    await waitFor(() => expect(screen.getByText("Revoke access")).toBeTruthy());
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByText("Revoke access")).toBeNull());
  });
});

describe("OrganizationUsersTable access (SPEC37 Appendix B)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <MemoryRouter>
          <OrganizationUsersTable
            users={[user()]}
            isLoading={false}
            organizationId="org-1"
            projectKey="p1"
          />
        </MemoryRouter>
      </WithGrants>,
    );

  it("without users::revoke there is no Revoke", () => {
    renderAs(["organizations::view", "users::view"]);
    expect(screen.queryAllByLabelText("Revoke from organization")).toHaveLength(0);
  });

  it("users::revoke brings Revoke", () => {
    renderAs(["organizations::view", "users::revoke"]);
    expect(screen.getAllByLabelText("Revoke from organization").length).toBeGreaterThan(0);
  });
});

describe("OrganizationUsersTable, opening a user (SPEC38 §6.5, H14, C15)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <MemoryRouter>
          <OrganizationUsersTable
            users={[user({ itemId: "u9" })]}
            isLoading={false}
            organizationId="org-1"
            projectKey="p1"
          />
        </MemoryRouter>
      </WithGrants>,
    );

  it("users::view alone: the row has no link, no pointer and no focus stop", () => {
    renderAs(["organizations::view", "users::view"]);
    expect(screen.queryByRole("button", { name: /Ada/ })).toBeNull();
    const row = screen.getAllByText("Ada Lovelace")[0].closest(".group") as HTMLElement;
    expect(row.getAttribute("tabindex")).toBeNull();
    expect(row.className).toContain("cursor-default");
    fireEvent.click(row);
    expect(h.navigate).not.toHaveBeenCalled();
  });

  it("users::details opens the user from the row", () => {
    renderAs(["organizations::view", "users::view", "users::details"]);
    const row = screen.getAllByText("Ada Lovelace")[0].closest(".group") as HTMLElement;
    expect(row.getAttribute("tabindex")).toBe("0");
    fireEvent.click(row);
    expect(h.navigate).toHaveBeenCalledWith("/base/iam/user-detail/u9");
  });
});
