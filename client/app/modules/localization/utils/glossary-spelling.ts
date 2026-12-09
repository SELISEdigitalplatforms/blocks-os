/**
 * How a glossary term may be spelled. A term is made of word parts: the words of a name with
 * spaces or hyphens, and the capitalized parts of a joined name ("RegDocBlocks" is Reg | Doc |
 * Blocks, "HTMLParser" is HTML | Parser). Between two parts a text may write nothing, one space
 * or one hyphen, so "Reg Doc Blocks", "RegDoc Blocks", "Reg-Doc-Blocks" and "regdocblocks" are
 * all "RegDocBlocks". Inside a part nothing may be inserted, so "Setup" never matches "set up".
 * Same rules as the server's GlossarySpelling (which also matches source texts this way).
 */
import { isNoSpaceCulture, isWordStart } from "@/modules/localization/utils/glossary-text";

const PART_SEPARATOR = /[\s\u00A0-]/u;
const UPPER = /\p{Lu}/u;
const LOWER = /\p{Ll}/u;
const DIGIT = /\p{Nd}/u;

/** A capital that starts a new part: after a lowercase letter or digit, or a capital followed by lowercase. */
const startsCapitalizedPart = (text: string, i: number) => {
  if (i === 0 || !UPPER.test(text[i])) return false;
  const previous = text[i - 1];
  if (LOWER.test(previous) || DIGIT.test(previous)) return true;
  return UPPER.test(previous) && i + 1 < text.length && LOWER.test(text[i + 1]);
};

/** The word parts of a term, in order; separators are dropped. */
export const spellingParts = (value: string): string[] => {
  const parts: string[] = [];
  let current = "";
  const text = value ?? "";
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (PART_SEPARATOR.test(c)) {
      if (current) parts.push(current);
      current = "";
      continue;
    }
    if (current && startsCapitalizedPart(text, i)) {
      parts.push(current);
      current = "";
    }
    current += c;
  }
  if (current) parts.push(current);
  return parts;
};

/** True when two spellings are the same term: the same parts, letter case aside. */
export const isSameTerm = (a: string, b: string): boolean => {
  const left = spellingParts(a).join("");
  return !!left && left.toLowerCase() === spellingParts(b).join("").toLowerCase();
};

const escapeRegExp = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, String.raw`\$&`);

export interface SpellingOccurrence {
  start: number;
  length: number;
}

/**
 * Where a spelling of `form` other than the exact one starts a word in `text` (any position in a
 * no-space language): another letter case, or the parts joined or split differently. The text is
 * searched as given; callers pass it with placeholders masked.
 */
export const findSpellingVariants = (
  text: string,
  form: string,
  targetCulture: string,
): SpellingOccurrence[] => {
  const parts = spellingParts(form);
  if (parts.length === 0 || !text) return [];
  const pattern = new RegExp(parts.map(escapeRegExp).join("[ \\u00A0-]?"), "giu");
  const substring = isNoSpaceCulture(targetCulture);
  const found: SpellingOccurrence[] = [];
  for (const match of text.matchAll(pattern)) {
    const start = match.index ?? 0;
    if (match[0] === form) continue;
    if (substring || isWordStart(text, start)) found.push({ start, length: match[0].length });
  }
  return found;
};
