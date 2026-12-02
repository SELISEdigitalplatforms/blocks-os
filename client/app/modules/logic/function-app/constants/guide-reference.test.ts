import { describe, expect, it } from "vitest";
import {
  CTX_GROUPS,
  CTX_ITEMS,
  ITEM_OF_CONTEXT_MEMBER,
  ITEM_OF_INTERFACE,
  itemById,
  type ICtxItem,
} from "@/modules/logic/function-app/constants/guide-reference";
import { SDK_DECLARATIONS } from "@/modules/logic/function-app/constants/sdk-types";

/** Member names of one interface of the SDK declarations (the lines at the member indent). */
const membersOf = (name: string): string[] => {
  const lines = SDK_DECLARATIONS.split("\n");
  const start = lines.findIndex((text) => text.startsWith(`  export interface ${name}`));
  if (start < 0) return [];
  const end = lines.findIndex((text, index) => index > start && text === "  }");
  return lines
    .slice(start + 1, end)
    .map((text) => /^ {4}(?:readonly )?(\w+)/.exec(text)?.[1])
    .filter((member): member is string => !!member);
};

const mentions = (item: ICtxItem, member: string) => [item.signature.join("\n"), (item.members ?? []).join(" ")].join("\n").includes(member);

describe("ctx reference", () => {
  it("EveryMemberOfFnContextAndFnResources_HasAnItem", () => {
    const members = [...membersOf("FnContext"), ...membersOf("FnResources")];
    expect(members.length).toBeGreaterThan(15);
    expect(members.filter((member) => !itemById(ITEM_OF_CONTEXT_MEMBER[member] ?? ""))).toEqual([]);
  });

  it("EveryMemberOfTheSubApis_IsNamedInItsItem", () => {
    const missing = Object.entries(ITEM_OF_INTERFACE).flatMap(([iface, itemId]) => {
      const item = itemById(itemId);
      return membersOf(iface)
        .filter((member) => !item || !mentions(item, member))
        .map((member) => `${iface}.${member}`);
    });
    expect(missing).toEqual([]);
  });

  it("MiddlewareHooksAndNext_AreCovered", () => {
    const hooks = membersOf("FnMiddleware");
    expect(hooks).toEqual(["before", "after", "error"]);
    expect(hooks.filter((hook) => !itemById(hook))).toEqual([]);
    expect(itemById("next")).toBeDefined();
  });

  it("ItemIdsAreUnique_AndEveryItemSitsInANinegroupsGroup", () => {
    const ids = CTX_ITEMS.map((item) => item.id);
    expect(new Set(ids).size).toBe(ids.length);
    expect(CTX_GROUPS).toHaveLength(9);
    const groups = new Set(CTX_GROUPS.map((group) => group.id));
    expect(CTX_ITEMS.filter((item) => !groups.has(item.group))).toEqual([]);
  });

  it("EveryErrorCodeNamed_IsAnSdkErrorCode", () => {
    const codes = new Set([...SDK_DECLARATIONS.matchAll(/'(FN_[A-Z_]+)'/g)].map((match) => match[1]));
    const unknown = CTX_ITEMS.flatMap((item) => item.errors ?? []).filter((code) => !codes.has(code));
    expect(unknown).toEqual([]);
  });
});
