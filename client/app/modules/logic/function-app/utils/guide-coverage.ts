import { ITEM_OF_CONTEXT_MEMBER, ITEM_OF_INTERFACE, itemById, type ICtxItem } from "@/modules/logic/function-app/constants/guide-reference";

/** Member names of one interface (or object type) of a declaration file (the lines at the member indent). */
const membersOf = (declarations: string, name: string): string[] => {
  const lines = declarations.split("\n");
  const isHead = (text: string) =>
    text.startsWith(`export interface ${name} `) || text.startsWith(`export interface ${name}<`) || text.startsWith(`export type ${name} = {`);
  const start = lines.findIndex(isHead);
  if (start < 0) return [];
  const end = lines.findIndex((text, index) => index > start && (text === "}" || text === "};"));
  return lines
    .slice(start + 1, end < 0 ? undefined : end)
    .map((text) => /^ {4}(?:readonly )?(\w+)/.exec(text)?.[1])
    .filter((member): member is string => !!member);
};

const mentions = (item: ICtxItem, member: string) => [item.signature.join("\n"), (item.members ?? []).join(" ")].join("\n").includes(member);

/**
 * The SDK members (from the service's `functions.d.ts`) the Guide's ctx reference does not explain yet: every member of
 * `FnContext` / `FnResources` needs an item, and every member of an interface an item documents must be named in it.
 * Empty = the Guide covers the SDK the service builds with.
 */
export const guideGaps = (functionsDts: string): string[] => {
  const contextGaps = [...membersOf(functionsDts, "FnContext"), ...membersOf(functionsDts, "FnResources")]
    .filter((member) => !itemById(ITEM_OF_CONTEXT_MEMBER[member] ?? ""))
    .map((member) => `guide: ctx.${member}`);
  const interfaceGaps = Object.entries(ITEM_OF_INTERFACE).flatMap(([name, itemId]) => {
    const item = itemById(itemId);
    return membersOf(functionsDts, name)
      .filter((member) => !item || !mentions(item, member))
      .map((member) => `guide: ${name}.${member}`);
  });
  return [...contextGaps, ...interfaceGaps];
};
