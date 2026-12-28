import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));

vi.mock("@/lib/http/http-client", () => ({ http: { get: h.get, post: h.post } }));

import { projectAccessService } from "./project-access.service";

describe("projectAccessService.getHistory (SPEC38 §6.3)", () => {
  beforeEach(() => {
    h.get.mockReset().mockResolvedValue({ isSuccess: true, totalCount: 0, changes: [] });
  });

  it("asks for one page of the project's history", async () => {
    await projectAccessService.getHistory({ projectGroupId: "g 1", page: 2, pageSize: 10 });
    expect(h.get).toHaveBeenCalledWith(
      "/api/ProjectAccess/History?projectGroupId=g+1&page=2&pageSize=10",
    );
  });

  it("adds the person, the search with its field and every environment and change", async () => {
    await projectAccessService.getHistory({
      projectGroupId: "g1",
      page: 0,
      pageSize: 10,
      userId: "u1",
      search: "tomas",
      environments: ["t-dev", "t-stg"],
      changes: ["Invited", "Removed"],
    });
    const url = new URL(`http://x${h.get.mock.calls[0][0] as string}`);
    expect(url.searchParams.get("userId")).toBe("u1");
    expect(url.searchParams.get("search")).toBe("tomas");
    expect(url.searchParams.get("searchField")).toBe("name");
    expect(url.searchParams.getAll("environments")).toEqual(["t-dev", "t-stg"]);
    expect(url.searchParams.getAll("changes")).toEqual(["Invited", "Removed"]);
  });

  it("sends the email field when asked", async () => {
    await projectAccessService.getHistory({
      projectGroupId: "g1",
      page: 0,
      pageSize: 10,
      search: "a@x.com",
      searchField: "email",
    });
    expect(h.get.mock.calls[0][0]).toContain("searchField=email");
  });
});
