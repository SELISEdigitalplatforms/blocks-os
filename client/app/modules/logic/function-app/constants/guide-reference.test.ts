import { describe, expect, it } from "vitest";
import {
  CTX_GROUPS,
  CTX_ITEMS,
  ITEM_OF_CONTEXT_MEMBER,
  ITEM_OF_INTERFACE,
  itemById,
  type ICtxItem,
} from "@/modules/logic/function-app/constants/guide-reference";
import { CLIENT_TYPE_FILES } from "@/modules/logic/function-app/constants/client-types";
import { EXAMPLES } from "@/modules/logic/function-app/constants/guide-examples";
import { GLOBAL_DECLARATIONS, SDK_DECLARATIONS } from "@/modules/logic/function-app/constants/sdk-types";
import { DEFAULT_FILES, FUNCTION_TEMPLATES, middlewareTemplate } from "@/modules/logic/function-app/constants/templates";

/** Member names of one interface (or object type) of the declarations (the lines at the member indent). */
const membersOf = (name: string, declarations = SDK_DECLARATIONS): string[] => {
  const lines = declarations.split("\n");
  const isHead = (text: string) =>
    text.startsWith(`  export interface ${name} `) ||
    text.startsWith(`  export interface ${name}<`) ||
    text.startsWith(`  export type ${name} = {`);
  const start = lines.findIndex(isHead);
  if (start < 0) return [];
  const end = lines.findIndex((text, index) => index > start && (text === "  }" || text === "  };"));
  return lines
    .slice(start + 1, end)
    .map((text) => /^ {4}(?:readonly )?(\w+)/.exec(text)?.[1])
    .filter((member): member is string => !!member);
};

const mentions = (item: ICtxItem, member: string) => [item.signature.join("\n"), (item.members ?? []).join(" ")].join("\n").includes(member);

describe("global author types", () => {
  it("EveryTypeOfTheSdkModule_IsAlsoGlobal_WithItsGenerics", () => {
    const exported = [...SDK_DECLARATIONS.matchAll(/^ {2}export (?:type|interface) (\w+)/gm)].map((match) => match[1]);
    expect(exported).toContain("FnHandler");
    expect(exported.filter((name) => !GLOBAL_DECLARATIONS.includes(`type ${name}`))).toEqual([]);
    expect(GLOBAL_DECLARATIONS).toContain('type FnHandler<I = unknown, O = unknown> = import("@seliseblocks/client/functions").FnHandler<I, O>;');
    expect(GLOBAL_DECLARATIONS).toContain("type FnUser = ");
  });
});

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

  it("EveryClientOfBlocksClient_IsNamedInTheCtxBlocksItem", () => {
    const text = CLIENT_TYPE_FILES["client.d.ts"] ?? "";
    const clients = [...(/export type BlocksClient = \{([^}]*)\}/.exec(text)?.[1] ?? "").matchAll(/^ {4}(\w+):/gm)].map((match) => match[1]);
    expect(clients).toContain("iam");
    const item = itemById(ITEM_OF_CONTEXT_MEMBER.blocks ?? "");
    expect(item).toBeDefined();
    expect(clients.filter((client) => !item?.members?.includes(client))).toEqual([]);
  });

  it("ExamplesTemplatesAndReference_UseOnlyTheCurrentSdkNames", () => {
    const code = [
      ...EXAMPLES.flatMap((example) => [example.code, ...example.notes]),
      ...FUNCTION_TEMPLATES.map((template) => template.code),
      middlewareTemplate("audit", ["before", "after", "error"]),
      ...Object.values(DEFAULT_FILES),
      ...CTX_ITEMS.flatMap((item) => [item.name, item.example, item.meaning, ...item.signature]),
    ].join("\n");
    const removed = /ctx\.(?:req|res|fail|secret|call|locals|socket|pubsub)\b|ctx\.blocks\.call\b|@blocks\/functions|wf:/g;
    expect(code.match(removed) ?? []).toEqual([]);
    expect(code).not.toContain("@seliseblocks/client/functions");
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
