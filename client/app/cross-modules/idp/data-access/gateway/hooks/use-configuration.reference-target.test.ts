import { describe, expect, it } from "vitest";

import type { PlatformSchema } from "@/cross-modules/idp/data-access/data-access.service";
import { toReferenceTarget } from "@/cross-modules/idp/data-access/gateway/hooks/use-configuration";

const field = (name: string, type = "String", isArray = false) =>
  ({ name, type, isArray, editAccessLevel: 0 }) as PlatformSchema["fields"][number];

const user = (rules: PlatformSchema["rules"]): PlatformSchema =>
  ({
    id: "u",
    schemaName: "User",
    collectionName: "Users",
    fields: [field("ItemId", "ID"), field("Email"), field("Password"), field("Salt"), field("Roles", "String", true)],
    rules,
  }) as PlatformSchema;

describe("toReferenceTarget (Identity and Access > Data Access lookups)", () => {
  it("offers only the properties the schema's rule flags don't block, and ItemId", () => {
    const target = toReferenceTarget(
      user({
        level: "Normal",
        fields: [
          { path: "Email", validation: "Allowed", default: "Blocked", defaultHasNoEffect: false },
          { path: "Roles", validation: "Warned", default: "Blocked", defaultHasNoEffect: false },
          { path: "Password", validation: "Blocked", default: "Blocked", defaultHasNoEffect: false },
        ],
      }),
    );
    // Salt has no flags at all: closed, as the server reads a missing entry.
    expect(target.fields.map((f) => f.name)).toEqual(["ItemId", "Email", "Roles"]);
    expect(target.isSystemEntity).toBe(true);
  });

  it("offers every property while rules are off (no flags); the server's save check still refuses a closed one", () => {
    expect(toReferenceTarget(user(null)).fields.map((f) => f.name)).toEqual(["ItemId", "Email", "Password", "Salt", "Roles"]);
  });
});
