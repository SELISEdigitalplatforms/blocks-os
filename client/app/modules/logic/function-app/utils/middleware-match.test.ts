import { describe, expect, it } from "vitest";
import type { IFunctionEntry, IMiddlewareEntry, IMiddlewareMatch } from "@/modules/logic/function-app/types/settings.types";
import { chainFor, hasRequestMatch, noMatchReason, sortMiddleware, staticMatch } from "@/modules/logic/function-app/utils/middleware-match";

/*
 * Mirrors blocks-functions packages/wrapper/test/unit/middleware.test.ts ("middleware matching"). The static part is
 * the same rule; routes, methods and roles are per request, so here they only mark a middleware as "some calls".
 */

const fn = (id: string, patch: Partial<IFunctionEntry> = {}): IFunctionEntry => ({
  id,
  name: id,
  visibility: "public",
  triggers: ["http"],
  routes: [],
  tags: [],
  skipMiddleware: [],
  ...patch,
});

const mw = (name: string, match?: IMiddlewareMatch, order = 100): IMiddlewareEntry => ({ name, order, phases: ["before"], match });

/** Names of the middleware that run for an http call of `target`, in run order. */
const seen = (target: IFunctionEntry, all: IMiddlewareEntry[], environment?: string) =>
  sortMiddleware(all)
    .filter((entry) => staticMatch(entry, target, "http", environment))
    .map((entry) => entry.name);

const ID_A = "a";

describe("middleware matching (every given field must match)", () => {
  it("ANDs functions and tags; a missing field matches anything", () => {
    const all = [mw("combo", { functions: { include: [ID_A, "c"] }, tags: { any: ["shop"] } }), mw("any")];
    expect(seen(fn(ID_A, { tags: ["shop"] }), all)).toEqual(["any", "combo"]);
    expect(seen(fn("b", { tags: ["shop"] }), all)).toEqual(["any"]); // not included
    expect(seen(fn("c"), all)).toEqual(["any"]); // no tag
  });

  it("exclude beats include; names or ids both work", () => {
    const all = [mw("m", { functions: { include: ["Alpha", "b"], exclude: [ID_A] } }), mw("not-b", { functions: { exclude: ["b"] } })];
    expect(seen(fn(ID_A, { name: "Alpha" }), all)).toEqual(["not-b"]);
    expect(seen(fn("b"), all)).toEqual(["m"]);
  });

  it("tags any / all / none", () => {
    const all = [mw("any", { tags: { any: ["shop", "nope"] } }), mw("all", { tags: { all: ["shop", "v2"] } }), mw("none", { tags: { none: ["legacy"] } })];
    expect(seen(fn(ID_A, { tags: ["shop", "v2"] }), all)).toEqual(["all", "any", "none"]);
    expect(seen(fn("b", { tags: ["shop", "legacy"] }), all)).toEqual(["any"]);
    expect(seen(fn("c", { tags: ["v2"] }), all)).toEqual(["none"]);
  });

  it("routes, methods and roles are per call: they match some calls, never decided here", () => {
    expect(hasRequestMatch(mw("orders-post", { routes: ["/orders/*"], methods: ["POST"] }))).toBe(true);
    expect(hasRequestMatch(mw("admins", { roles: { any: ["admin"] } }))).toBe(true);
    expect(hasRequestMatch(mw("plain", { tags: { any: ["x"] } }))).toBe(false);
    expect(chainFor(fn(ID_A), [mw("by-id", { routes: ["/orders/:id"] })]).before[0].conditional).toBe(true);
  });

  it("access, environments, triggers and skipMiddleware", () => {
    const all = [
      mw("private-only", { access: ["private"] }),
      mw("prod-only", { environments: ["prod"] }),
      mw("test-only", { environments: ["test"] }),
      mw("all-http", { triggers: ["http"] }),
      mw("queue-only", { triggers: ["queue"] }),
    ];
    expect(seen(fn("pub"), all, "test")).toEqual(["all-http", "test-only"]);
    expect(seen(fn("priv", { visibility: "private" }), all, "test")).toEqual(["all-http", "private-only", "test-only"]);
    expect(seen(fn("quiet", { skipMiddleware: ["all-http"] }), all, "test")).toEqual(["test-only"]);
    expect(noMatchReason(all[4], fn("pub"), "test")).toBe("triggers");
  });

  it("sorts by order, then by name on ties", () => {
    const all = [mw("zeta", undefined, 1), mw("beta", undefined, 1), mw("first", undefined, -5), mw("alpha", undefined, 2)];
    expect(seen(fn(ID_A), all)).toEqual(["first", "beta", "zeta", "alpha"]);
  });

  it("queue runs of an action function match a queue rule; after never runs for them", () => {
    const job = fn("job", { triggers: ["action"] });
    expect(staticMatch(mw("queue-only", { triggers: ["queue"] }), job, "queue")).toBe(true);
    expect(staticMatch({ ...mw("late"), phases: ["after"] }, job, "action")).toBe(false);
  });
});
