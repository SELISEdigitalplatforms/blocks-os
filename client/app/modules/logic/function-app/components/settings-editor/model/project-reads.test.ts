import { describe, expect, it } from "vitest";
import { functionUses, projectUses, sharedCodePaths } from "@/modules/logic/function-app/components/settings-editor/model/project-reads";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";

const fn = (id: string, skipMiddleware: string[] = []): IFunctionEntry => ({ id, name: id, visibility: "private", triggers: ["http"], routes: [], tags: [], skipMiddleware });
const auth: IMiddlewareEntry = { name: "auth", order: 1, phases: ["before"] };

const CREATE_ORDER = "create-order";
const AUTH_FILE = "middleware/auth.ts";

const files = new Map([
  ["functions/create-order.ts", 'import { z } from "zod"; export default (ctx) => ctx.config.MAIL_HOST;'],
  ["functions/ship.ts", "export default async (ctx) => ctx.secrets.get('CARRIER_KEY') + ctx.config.MAIL_HOST;"],
  [AUTH_FILE, 'import jwt from "jose"; export default (ctx) => ctx.config.ISSUER;'],
  ["init.ts", "export default () => undefined;"],
]);

describe("projectUses", () => {
  it("SharedFiles_RunBeforeEachFunction_UnlessItSkipsThem", () => {
    expect(sharedCodePaths(fn("a"), [auth])).toEqual(["init.ts", AUTH_FILE]);
    expect(sharedCodePaths(fn("a", ["auth"]), [auth])).toEqual(["init.ts"]);
  });

  it("FunctionUses_HasConfigSecretsAndPackages_IncludingMiddleware", () => {
    const uses = functionUses(fn(CREATE_ORDER), [auth], undefined, files);

    expect(uses.config.map((read) => read.name)).toEqual(["ISSUER", "MAIL_HOST"]);
    expect(uses.config.find((read) => read.name === "ISSUER")?.from).toBe(AUTH_FILE);
    expect(uses.packages).toEqual(["jose", "zod"]);
  });

  it("EachName_ListsEveryFunctionThatReadsIt", () => {
    const all = projectUses([fn(CREATE_ORDER), fn("ship")], [auth], undefined, files);

    expect(all.config.get("MAIL_HOST")).toEqual([CREATE_ORDER, "ship"]);
    expect(all.config.get("ISSUER")).toEqual([CREATE_ORDER, "ship"]);
    expect(all.secrets.get("CARRIER_KEY")).toEqual(["ship"]);
    expect(all.byFunction.get("ship")?.secrets).toEqual([{ name: "CARRIER_KEY" }]);
  });
});
