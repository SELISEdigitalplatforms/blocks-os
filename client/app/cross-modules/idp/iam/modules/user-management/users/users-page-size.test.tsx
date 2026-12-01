import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { NuqsTestingAdapter, type UrlUpdateEvent } from "nuqs/adapters/testing";
import { beforeEach, describe, expect, it, vi } from "vitest";

// Rows per page on IAM › Users (#234). Unlike users.test.tsx, this file keeps the real
// URL-state hooks (nuqs) and the real Pagination, so it can observe what a size change
// writes to the URL and what the list request then asks for.

vi.mock(
  "@blocks-idp/iam/hooks/use-grant-scope",
  () => import("@/test-utils/__mocks__/grant-scope.mock"),
);
vi.mock(
  "@blocks-idp/iam/hooks/use-user-manageability",
  () => import("@/test-utils/__mocks__/user-manageability.mock"),
);

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));

type UsersRequest = {
  page: number;
  pageSize: number;
  projectKey: string;
  query: string;
  filter: Record<string, unknown>;
  sort: Record<string, unknown>;
};

const h = vi.hoisted(() => ({
  requests: [] as UsersRequest[],
  data: { data: [], totalCount: 0 } as { data: unknown[]; totalCount: number },
}));

vi.mock("@blocks-idp/iam/hooks/use-user", () => ({
  useGetUsers: (request: UsersRequest) => {
    h.requests.push(request);
    return { isLoading: false, isFetching: false, data: h.data };
  },
}));
vi.mock("@blocks-idp/iam/hooks/use-organization", () => ({
  useGetEnabledOrganizationsInfinite: () => ({
    data: { pages: [{ organizations: [{ itemId: "default", name: "Default" }] }] },
    hasNextPage: false,
  }),
  getEnabledOrganizationsFromPages: (pages: Array<{ organizations: unknown[] }>) =>
    pages.flatMap((page) => page.organizations),
  useGetOrganizationConfig: () => ({ data: { isMultiOrgEnabled: false } }),
}));
vi.mock("./users-table", () => ({
  UsersTable: (props: { users: unknown[] }) => (
    <div data-testid="users-table">rows:{props.users.length}</div>
  ),
}));
vi.mock("@blocks-idp/iam/hooks/use-bulk-user-roles", () => ({
  usePreviewBulkRoleChange: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useSubmitBulkRoleChange: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock("./bulk-roles-dialog", () => ({ BulkRolesDialog: () => null }));
vi.mock("./bulk-role-review-dialog", () => ({ BulkRoleReviewDialog: () => null }));
// Only the toolbar's controls are stubbed; its URL-state hooks stay real.
vi.mock("./users-filter-toolbar", async (importOriginal) => ({
  ...(await importOriginal<typeof import("./users-filter-toolbar")>()),
  UsersSearchFilter: () => <div data-testid="search-filter" />,
  UsersDateFilters: () => <div data-testid="date-filter" />,
}));

import { Users } from "./users";

const rows = (count: number) =>
  Array.from({ length: count }, (_, i) => ({ itemId: `u${i + 1}`, roles: {} }));

const lastRequest = () => h.requests.at(-1) as UsersRequest;

const renderUsers = (searchParams: string) => {
  const onUrlUpdate = vi.fn<(event: UrlUpdateEvent) => void>();
  render(
    <NuqsTestingAdapter hasMemory searchParams={searchParams} onUrlUpdate={onUrlUpdate}>
      <Users />
    </NuqsTestingAdapter>,
  );
  return onUrlUpdate;
};

const chooseRowsPerPage = async (size: string) => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("combobox"));
  await user.click(screen.getByRole("option", { name: size }));
};

const lastUrl = (onUrlUpdate: ReturnType<typeof renderUsers>) =>
  (onUrlUpdate.mock.calls.at(-1)?.[0] as UrlUpdateEvent).searchParams;

beforeEach(() => {
  vi.clearAllMocks();
  h.requests = [];
  h.data = { data: rows(10), totalCount: 60 };
});

describe("Users — Rows per page returns to the first page", () => {
  it("changing Rows per page from page index 0 requests page 0 at the new size", async () => {
    // H1, H4
    const onUrlUpdate = renderUsers("?pageSize=10");
    expect(lastRequest()).toMatchObject({ page: 0, pageSize: 10 });
    const before = h.requests.length;

    await chooseRowsPerPage("25");

    await waitFor(() => expect(lastRequest()).toMatchObject({ page: 0, pageSize: 25 }));
    // C5: nothing between the selection and the settled list asks for a later page.
    expect(h.requests.slice(before).every((request) => request.page === 0)).toBe(true);
    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    const url = lastUrl(onUrlUpdate);
    expect(url.get("pageSize")).toBe("25");
    expect([null, "0"]).toContain(url.get("page"));
  });

  it("changing Rows per page from a later page requests page 0 at the new size", async () => {
    // H2, H5, H6, H8, C9, C12
    const onUrlUpdate = renderUsers(
      "?page=2&pageSize=10&name=alice&selected-filter=name&roles=r1&accountStates=Active" +
        "&joinedOn-start=2026-01-01&sort-property=Email&sort-isDescending=true",
    );
    const beforeChange = lastRequest();
    expect(beforeChange).toMatchObject({ page: 2, pageSize: 10, query: "alice" });
    expect(beforeChange.filter).toMatchObject({ name: "alice", joinedOn: "2026-01-01" });
    const before = h.requests.length;
    onUrlUpdate.mockClear();

    await chooseRowsPerPage("25");

    await waitFor(() => expect(lastRequest()).toMatchObject({ page: 0, pageSize: 25 }));
    expect(h.requests.slice(before).every((request) => request.page === 0)).toBe(true);
    const afterChange = lastRequest();
    expect(afterChange.projectKey).toBe("tenant-1");
    expect(afterChange.query).toEqual(beforeChange.query);
    expect(afterChange.filter).toEqual(beforeChange.filter);
    expect(afterChange.sort).toEqual(beforeChange.sort);
    expect(afterChange.sort).toEqual({ property: "Email", isDescending: true });

    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    // Let any later (wrong) update land before counting.
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(onUrlUpdate).toHaveBeenCalledTimes(1);
    const url = lastUrl(onUrlUpdate);
    expect(url.get("pageSize")).toBe("25");
    expect([null, "0"]).toContain(url.get("page"));
    expect(url.get("name")).toBe("alice");
    // "name" is the key's default, which nuqs leaves out of the URL (clearOnDefault).
    expect([null, "name"]).toContain(url.get("selected-filter"));
    expect(url.get("roles")).toBe("r1");
    expect(url.get("accountStates")).toBe("Active");
    expect(url.get("joinedOn-start")).toBe("2026-01-01");
    expect(url.get("sort-property")).toBe("Email");
    expect(url.get("sort-isDescending")).toBe("true");
    expect(screen.getByText("Page 1 of 3")).toBeTruthy();
  });

  it("changing to a smaller size on a later page requests page 0 at that size", async () => {
    // H3
    h.data = { data: rows(25), totalCount: 60 };
    const onUrlUpdate = renderUsers("?page=1&pageSize=25");
    expect(lastRequest()).toMatchObject({ page: 1, pageSize: 25 });

    await chooseRowsPerPage("10");

    await waitFor(() => expect(lastRequest()).toMatchObject({ page: 0, pageSize: 10 }));
    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    const url = lastUrl(onUrlUpdate);
    expect([null, "10"]).toContain(url.get("pageSize"));
    expect([null, "0"]).toContain(url.get("page"));
    expect(screen.getByText("Page 1 of 6")).toBeTruthy();
  });

  it("moves to page index 1 at the new size on Next after a size change", async () => {
    // H11, C3
    const onUrlUpdate = renderUsers("?pageSize=10");
    await chooseRowsPerPage("25");
    await waitFor(() => expect(lastRequest()).toMatchObject({ page: 0, pageSize: 25 }));

    await userEvent.setup().click(screen.getByRole("button", { name: "Go to next page" }));

    await waitFor(() => expect(lastRequest()).toMatchObject({ page: 1, pageSize: 25 }));
    await waitFor(() => expect(lastUrl(onUrlUpdate).get("page")).toBe("1"));
    expect(lastUrl(onUrlUpdate).get("pageSize")).toBe("25");
    expect(screen.getByText("Page 2 of 3")).toBeTruthy();
  });

  it("requests an opened page past the end as given and does not step back", async () => {
    // C1 (D3)
    h.data = { data: [], totalCount: 11 };
    const onUrlUpdate = renderUsers("?page=1&pageSize=25");

    expect(lastRequest()).toMatchObject({ page: 1, pageSize: 25 });
    expect(h.requests.every((request) => request.page === 1)).toBe(true);
    expect(screen.getByTestId("users-table").textContent).toContain("rows:0");
    expect(screen.queryByText(/Page \d+ of/)).toBeNull();
    expect(onUrlUpdate).not.toHaveBeenCalled();
  });

  it("shows no pagination and no size choice for an empty list", () => {
    // C2
    h.data = { data: [], totalCount: 0 };
    renderUsers("");

    expect(screen.queryByText("Rows per page")).toBeNull();
    expect(screen.queryByText(/Page \d+ of/)).toBeNull();
  });
});
