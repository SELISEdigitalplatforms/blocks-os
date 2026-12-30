import { describe, expect, it } from "vitest";
import {
  CTX_GROUPS,
  CTX_ITEMS,
  ITEM_OF_CONTEXT_MEMBER,
  itemById,
} from "@/modules/logic/function-app/constants/guide-reference";
import { CLIENT_TYPE_FILES } from "@/modules/logic/function-app/constants/client-types";
import { EXAMPLES } from "@/modules/logic/function-app/constants/guide-examples";
import { DEFAULT_FILES, FUNCTION_TEMPLATES, middlewareTemplate } from "@/modules/logic/function-app/constants/templates";

describe("ctx reference", () => {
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
    expect(["before", "after", "error", "next"].filter((hook) => !itemById(hook))).toEqual([]);
  });

  it("ItemIdsAreUnique_AndEveryItemSitsInANinegroupsGroup", () => {
    const ids = CTX_ITEMS.map((item) => item.id);
    expect(new Set(ids).size).toBe(ids.length);
    expect(CTX_GROUPS).toHaveLength(9);
    const groups = new Set(CTX_GROUPS.map((group) => group.id));
    expect(CTX_ITEMS.filter((item) => !groups.has(item.group))).toEqual([]);
  });

  it("TheRequestItemExplainsTheWorkflowIdempotencyKey_WithADbUniqueIndexExample", () => {
    const item = itemById("ctx.request");
    expect(item?.meaning).toContain("Idempotency-Key (executionId:nodeId:itemIndex)");
    expect(item?.meaning).toContain("ctx.request.idempotencyKey");
    expect(item?.members).toContain("idempotencyKey");
    expect(item?.example).toContain("ctx.request.idempotencyKey");
    expect(item?.example).toContain("unique: true");
    expect(item?.example).toContain("FN_DB_DUPLICATE_KEY");
  });
});
