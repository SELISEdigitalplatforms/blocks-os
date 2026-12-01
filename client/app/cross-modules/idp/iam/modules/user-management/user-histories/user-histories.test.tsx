import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  isLoading: false,
  isFetching: false,
  data: { items: [], totalCount: 0 } as { items: unknown[]; totalCount: number },
  listProps: null as Record<string, unknown> | null,
  payloads: [] as Record<string, unknown>[],
}));

vi.mock("@blocks-idp/iam/security/hooks", () => ({
  useActivities: (payload: Record<string, unknown>) => {
    h.payloads.push(payload);
    return { isLoading: h.isLoading, isFetching: h.isFetching, data: h.data };
  },
}));
vi.mock("@blocks-idp/iam/security/mappers/activity.mapper", () => ({
  toActivityRowViewModel: (item: { itemId: string }) => ({ id: item.itemId }),
}));
vi.mock("@blocks-idp/iam/security/components/activity-list", () => ({
  ActivityList: (props: Record<string, unknown>) => {
    h.listProps = props;
    return <div data-testid="activity-list">rows:{(props.rows as unknown[]).length}</div>;
  },
}));

import { UserHistories } from "./user-histories";

beforeEach(() => {
  vi.clearAllMocks();
  h.isLoading = false;
  h.isFetching = false;
  h.data = { items: [], totalCount: 0 };
  h.payloads = [];
});

describe("UserHistories", () => {
  it("maps activity items into rows for the list", () => {
    h.data = { items: [{ itemId: "a" }, { itemId: "b" }], totalCount: 2 };
    render(<UserHistories id="u1" projectKey="p1" />);
    expect((screen.getByTestId("activity-list") as HTMLElement).textContent).toContain("rows:2");
  });

  it("marks the list as loading while fetching", () => {
    h.isFetching = true;
    render(<UserHistories id="u1" projectKey="p1" />);
    expect(h.listProps?.isLoading).toBe(true);
  });

  it("shows the pagination even when there is only one record", () => {
    h.data = { items: [{ itemId: "a" }], totalCount: 1 };
    render(<UserHistories id="u1" projectKey="p1" />);
    expect(screen.getByText("Page 1 of 1")).toBeTruthy();
    // One record fits every size, so there is nothing to choose.
    expect(screen.queryByText("Rows per page")).toBeNull();
  });

  it("hides the pagination when there are no records", () => {
    render(<UserHistories id="u1" projectKey="p1" />);
    expect(screen.queryByText(/Page \d+ of/)).toBeNull();
  });
});

// Rows per page on User detail › History (#234): a size change starts again from the
// first page, so the request never keeps a page index that the new size may not have.
describe("UserHistories — Rows per page", () => {
  const lastPayload = () => h.payloads.at(-1);
  const goToNextPage = (user: ReturnType<typeof userEvent.setup>) =>
    user.click(screen.getByRole("button", { name: "Go to next page" }));
  const chooseRowsPerPage = async (user: ReturnType<typeof userEvent.setup>, size: string) => {
    await user.click(screen.getByRole("combobox"));
    await user.click(screen.getByRole("option", { name: size }));
  };

  beforeEach(() => {
    h.data = { items: [{ itemId: "a" }], totalCount: 60 };
  });

  it("starts at page index 0 with 10 rows", () => {
    // C13
    render(<UserHistories id="u1" projectKey="p1" />);
    expect(lastPayload()).toEqual({
      userId: "u1",
      page: 0,
      pageSize: 10,
      filter: { categories: [] },
    });
  });

  it("changing Rows per page from a later page requests page 0 at the new size", async () => {
    // H9, C9, C12
    const user = userEvent.setup();
    render(<UserHistories id="u1" projectKey="p1" />);
    await goToNextPage(user);
    await goToNextPage(user);
    expect(screen.getByText("Page 3 of 6")).toBeTruthy();
    const before = h.payloads.length;

    await chooseRowsPerPage(user, "25");

    await waitFor(() =>
      expect(lastPayload()).toEqual({
        userId: "u1",
        page: 0,
        pageSize: 25,
        filter: { categories: [] },
      }),
    );
    expect(h.payloads.slice(before).every((payload) => payload.page === 0)).toBe(true);
    expect(screen.getByText("Page 1 of 3")).toBeTruthy();
  });

  it("changing Rows per page from page index 0 requests page 0 at the new size", async () => {
    // H10
    const user = userEvent.setup();
    render(<UserHistories id="u1" projectKey="p1" />);

    await chooseRowsPerPage(user, "50");

    await waitFor(() => expect(lastPayload()).toMatchObject({ page: 0, pageSize: 50 }));
    expect(screen.getByText("Page 1 of 2")).toBeTruthy();
  });

  it("moves to page index 1 at the new size on Next after a size change", async () => {
    // H12
    const user = userEvent.setup();
    render(<UserHistories id="u1" projectKey="p1" />);
    await goToNextPage(user);
    await goToNextPage(user);
    await chooseRowsPerPage(user, "25");
    await waitFor(() => expect(lastPayload()).toMatchObject({ page: 0, pageSize: 25 }));

    await goToNextPage(user);

    expect(lastPayload()).toMatchObject({ userId: "u1", page: 1, pageSize: 25 });
    expect(screen.getByText("Page 2 of 3")).toBeTruthy();
  });
});
