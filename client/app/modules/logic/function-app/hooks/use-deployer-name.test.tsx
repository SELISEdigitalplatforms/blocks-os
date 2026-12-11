import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderHook } from "@testing-library/react";
import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";

const auth = { sub: "blocks|me" as string | null };
vi.mock("@seliseblocks/genesis-os/store", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os/store")>()),
  useAuthStore: (select: (state: { user: { sub: string | null } }) => unknown) => select({ user: { sub: auth.sub } }),
}));
const info = { commit: null as { authorId: string; authorEmail: string | null } | null };
vi.mock("@/modules/logic/function-app/components/deploy-dialog/use-deploy-review", () => ({ useVersionInfo: () => ({ commit: info.commit, number: 3 }) }));

import { useDeployerName } from "@/modules/logic/function-app/hooks/use-deployer-name";

const USER = "blocks|75516e02-aaaa";
const nameOf = (userId: string | null, commitId: string | null) =>
  renderHook(() => useDeployerName(userId, commitId), { wrapper: makeHookWrapper() }).result.current;

describe("useDeployerName", () => {
  beforeEach(() => {
    auth.sub = "blocks|me";
    info.commit = null;
  });

  it("NoUser_GivesNull", () => {
    expect(nameOf(null, "c1")).toBeNull();
  });

  it("TheSignedInPerson_IsYou", () => {
    expect(nameOf("blocks|me", "c1")).toBe("you");
  });

  it("TheVersionAuthor_ShowsByEmailName", () => {
    info.commit = { authorId: USER, authorEmail: "nadia.rahman@example.com" };
    expect(nameOf(USER, "c1")).toBe("nadia.rahman");
  });

  it("Unknown_IsSomeone_NeverTheRawId", () => {
    expect(nameOf(USER, "c1")).toBe("someone");
    info.commit = { authorId: "other", authorEmail: "x@example.com" };
    expect(nameOf(USER, "c1")).toBe("someone");
  });
});
