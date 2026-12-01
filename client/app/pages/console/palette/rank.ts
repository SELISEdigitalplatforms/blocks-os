/**
 * Relevance scoring for the palette's search.
 *
 * cmdk does its own filtering and claims to reorder by score, but it reorders the DOM inside
 * each group and leaves the groups themselves where they are — so a command whose name is
 * exactly what you typed still renders below a group that merely matched a keyword. Scoring
 * here instead lets the palette collapse to one flat, ranked list while searching, which is
 * what makes the best match land on the first row.
 *
 * The bands are deliberately coarse and 100 apart: a match class always beats a weaker one,
 * and the within-band tiebreak is only ever a length penalty, so ordering stays explainable
 * rather than being the output of a similarity heuristic nobody can predict.
 */

const EXACT = 1100;
const PREFIX = 1000;
const WORD_PREFIX = 900;
const SUBSTRING = 800;
/** Every term of a multi-word query starts a word of the name, in any order ("people invite"). */
const NAME_TERMS = 700;
const KEYWORD_EXACT = 600;
const KEYWORD_PREFIX = 500;
const KEYWORD_SUBSTRING = 400;
/** Every term starts a word of the name or of a keyword ("acme prod" → Production, of Acme). */
const MIXED_TERMS = 300;
const SUBSEQUENCE = 200;
const KEYWORD_SUBSEQUENCE = 100;

/** Capped below the 100-point gap between bands, so it can never demote a better match. */
const lengthPenalty = (text: string) => Math.min(text.length, 99);

const WORD_SEPARATOR = /[\s\-_/·&]+/;

const wordsOf = (text: string) => text.split(WORD_SEPARATOR).filter(Boolean);

/** Punctuation and spacing dropped, so "preprod" finds "Pre-Prod" and "prodshadow" "Prod Shadow". */
const compact = (text: string) => text.replace(/[^\p{L}\p{N}]+/gu, "");

const startsAnyWord = (text: string, query: string) =>
  wordsOf(text).some((word) => word.startsWith(query));

const contains = (text: string, query: string) => {
  if (text.includes(query)) return true;
  const compactQuery = compact(query);
  return compactQuery.length > 0 && compact(text).includes(compactQuery);
};

/**
 * Whether `query`'s characters appear in `text` in order, starting at the beginning of one of
 * its words. Anchoring the first character is what keeps "vp" finding "View People" without
 * "ac" also finding "Create Secret" through two letters buried mid-word.
 */
function isWordAnchoredSubsequence(text: string, query: string): boolean {
  return wordsOf(text).some((word, index, words) => {
    if (!word.startsWith(query[0] ?? "")) return false;
    const rest = words.slice(index).join(" ");
    let cursor = 0;
    for (const character of rest) {
      if (character === query[cursor]) cursor += 1;
      if (cursor === query.length) return true;
    }
    return false;
  });
}

/**
 * Keywords include each row's description. Fuzzy-matching across a whole sentence matches
 * nearly any short query, so only short keyword phrases are considered for subsequences.
 */
const MAX_FUZZY_KEYWORD_WORDS = 3;

/** Higher is better. `0` means no match at all and the row should not render. */
export function scoreCommand(name: string, keywords: string[], rawQuery: string): number {
  const query = rawQuery.trim().toLowerCase().replace(/\s+/g, " ");
  if (!query) return 1;

  const haystack = name.toLowerCase();

  if (haystack === query) return EXACT;
  if (haystack.startsWith(query)) return PREFIX - lengthPenalty(haystack);
  if (startsAnyWord(haystack, query)) return WORD_PREFIX - lengthPenalty(haystack);
  if (contains(haystack, query)) return SUBSTRING - lengthPenalty(haystack);

  const queryTerms = query.split(" ");
  const multiTerm = queryTerms.length > 1;
  if (multiTerm && queryTerms.every((term) => startsAnyWord(haystack, term))) {
    return NAME_TERMS - lengthPenalty(haystack);
  }

  const terms = keywords.filter(Boolean).map((keyword) => keyword.toLowerCase());
  if (terms.some((term) => term === query)) return KEYWORD_EXACT;
  if (terms.some((term) => term.startsWith(query) || startsAnyWord(term, query))) {
    return KEYWORD_PREFIX;
  }
  if (terms.some((term) => contains(term, query))) return KEYWORD_SUBSTRING;

  if (
    multiTerm &&
    queryTerms.every(
      (term) =>
        startsAnyWord(haystack, term) || terms.some((keyword) => startsAnyWord(keyword, term)),
    )
  ) {
    return MIXED_TERMS - lengthPenalty(haystack);
  }

  if (isWordAnchoredSubsequence(haystack, query)) return SUBSEQUENCE - lengthPenalty(haystack);
  if (
    terms.some(
      (term) =>
        wordsOf(term).length <= MAX_FUZZY_KEYWORD_WORDS && isWordAnchoredSubsequence(term, query),
    )
  ) {
    return KEYWORD_SUBSEQUENCE;
  }

  return 0;
}
