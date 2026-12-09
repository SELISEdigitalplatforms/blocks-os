/**
 * How a glossary term may be spelled. A term is made of word parts: the words of a name with
 * spaces or hyphens, and the capitalized parts of a joined name ("RegDocBlocks" is Reg | Doc |
 * Blocks, "HTMLParser" is HTML | Parser). Between two parts a text may write nothing, one space
 * or one hyphen, so "Reg Doc Blocks", "RegDoc Blocks", "Reg-Doc-Blocks" and "regdocblocks" are
 * all "RegDocBlocks". Inside a part nothing may be inserted, so "Setup" never matches "set up".
 * A run of capitals followed by lowercase letters is read both ways: the last capital starting the
 * next word ("HTML Parser") or the whole run being a word ("DELTA group" for "DELTAgroup"), see
 * `spellingLayout`. Same rules as the server's GlossarySpelling (which also matches source texts).
 */
import { isNoSpaceCulture, isWordStart } from "@/modules/localization/utils/glossary-text";

/** Whitespace (`\s` already includes the no-break space) or a hyphen. */
const PART_SEPARATOR = /[\s-]/u;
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

/** A lowercase letter right after two or more capitals: "DELTAgroup" may be "DELTA group". */
const endsCapitalRun = (text: string, i: number) =>
  i >= 2 && LOWER.test(text[i]) && UPPER.test(text[i - 1]) && UPPER.test(text[i - 2]);

/**
 * The term written without separators, and the offsets in it where a text may put one separator:
 * between two parts, and also after a run of two or more capitals that lowercase letters follow,
 * so both "HTML Parser" and "HTMLP arser", or "DELT Agroup" and "DELTA group", are accepted.
 */
export const spellingLayout = (text = ""): { compact: string; offsets: Set<number> } => {
  let compact = "";
  const offsets = new Set<number>();
  let separated = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (PART_SEPARATOR.test(c)) {
      separated = compact.length > 0;
      continue;
    }
    if (compact && (separated || startsCapitalizedPart(text, i) || endsCapitalRun(text, i)))
      offsets.add(compact.length);
    separated = false;
    compact += c;
  }
  return { compact, offsets };
};

/** The word parts of a term, in order; separators are dropped. */
export const spellingParts = (text = ""): string[] => {
  const parts: string[] = [];
  let current = "";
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
  const { compact, offsets } = spellingLayout(form);
  if (!compact || !text) return [];
  let source = "";
  for (let i = 0; i < compact.length; i++) {
    if (offsets.has(i)) source += String.raw`[ \u00A0-]?`;
    source += escapeRegExp(compact[i]);
  }
  // RegExp stays because a matcher without it would change what matches: "iu" compares per code point
  // with Unicode simple case folding, and no string API has that mapping (toLowerCase/toUpperCase use
  // full mappings, localeCompare and Intl.Collator locale rules), so variants with letters such as a
  // dotted capital I, sharp s or the Kelvin sign would match differently and offsets could shift.
  // Every character of `form` is escaped and the only quantifier is one optional separator between
  // literals, so the pattern runs in linear time.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const pattern = new RegExp(source, "giu");
  const substring = isNoSpaceCulture(targetCulture);
  const found: SpellingOccurrence[] = [];
  for (const match of text.matchAll(pattern)) {
    const start = match.index ?? 0;
    if (match[0] === form) continue;
    if (substring || isWordStart(text, start)) found.push({ start, length: match[0].length });
  }
  return found;
};
