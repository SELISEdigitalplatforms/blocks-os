import { GlossaryMatch } from "@/modules/localization/models/glossary-match";
import { IGlossary } from "@/modules/localization/models/language";
import { isSameTerm } from "@/modules/localization/utils/glossary-spelling";

/**
 * The server's unique-name form (`ToLowerInvariant`): each code point lower-cased on its own,
 * whatever the browser's locale, and "İ" kept as it is.
 */
export const normalizeGlossaryName = (name: string): string =>
  Array.from(name.trim().normalize("NFC"), (char) =>
    char === "İ" ? char : char.toLowerCase(),
  ).join("");

/**
 * Returns the glossary whose name matches `name` regardless of letter case,
 * ignoring the glossary currently being edited.
 */
export const findDuplicateGlossary = (
  name: string,
  glossaries: IGlossary[] | undefined,
  excludeItemId?: string,
): IGlossary | undefined => {
  const normalized = normalizeGlossaryName(name);
  if (!normalized) {
    return undefined;
  }
  return glossaries?.find(
    (glossary) =>
      glossary.itemId !== excludeItemId &&
      normalizeGlossaryName(glossary.name ?? "") === normalized,
  );
};

/**
 * The glossary (not Deprecated, not `excludeItemId`) whose name or a variant is the same term as
 * `name` written another way: equal once letter case and the spacing between word parts are
 * ignored ("Reg Doc Blocks" and "RegDocBlocks"). The server refuses to save such a duplicate.
 */
export const findSameTermGlossary = (
  name: string,
  glossaries: IGlossary[] | undefined,
  excludeItemId?: string,
): IGlossary | undefined => {
  if (!name.trim()) return undefined;
  return glossaries?.find(
    (glossary) =>
      glossary.itemId !== excludeItemId &&
      glossary.status !== "deprecated" &&
      [glossary.name ?? "", ...(glossary.variants ?? [])].some((value) => isSameTerm(value, name)),
  );
};

/**
 * True when `name` already is one of the matched glossaries: its name, a variant or the matched
 * text, regardless of letter case or spacing. "Add to glossary" is pointless for it.
 */
export const isMatchedGlossaryName = (name: string, matches: GlossaryMatch[]): boolean => {
  const normalized = normalizeGlossaryName(name);
  if (!normalized) return false;
  return matches.some((match) =>
    [match.glossary.name ?? "", match.surface, ...match.meta.variants].some(
      (value) => normalizeGlossaryName(value) === normalized || isSameTerm(value, name),
    ),
  );
};
