/** Search over the workspace files that are already loaded. No React here. */

export interface ISearchHit {
  /** 1-based line. */
  line: number;
  /** The line without its leading spaces. */
  text: string;
  /** Where the match sits inside `text`. */
  start: number;
  end: number;
  /** 1-based column of the match in the file (for the cursor). */
  column: number;
}

export interface ISearchFile {
  path: string;
  hits: ISearchHit[];
}

export const MIN_QUERY = 2;
export const MAX_FILES = 100;
export const MAX_HITS_PER_FILE = 50;

const hitsIn = (content: string, query: string, caseSensitive: boolean): ISearchHit[] => {
  const needle = caseSensitive ? query : query.toLowerCase();
  const hits: ISearchHit[] = [];
  const lines = content.split("\n");
  for (let index = 0; index < lines.length && hits.length < MAX_HITS_PER_FILE; index += 1) {
    const raw = lines[index];
    const at = (caseSensitive ? raw : raw.toLowerCase()).indexOf(needle);
    if (at < 0) continue;
    const indent = raw.length - raw.trimStart().length;
    hits.push({ line: index + 1, text: raw.trim(), start: Math.max(0, at - indent), end: Math.max(0, at - indent) + needle.length, column: at + 1 });
  }
  return hits;
};

/** Files (path order) with the lines that contain `query`. Too short a query finds nothing. */
export const searchFiles = (files: ReadonlyMap<string, string>, query: string, caseSensitive = false): ISearchFile[] => {
  const text = query.trim();
  if (text.length < MIN_QUERY) return [];
  return [...files.entries()]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([path, content]) => ({ path, hits: hitsIn(content, text, caseSensitive) }))
    .filter((file) => file.hits.length > 0)
    .slice(0, MAX_FILES);
};

export const countHits = (results: readonly ISearchFile[]) => results.reduce((sum, file) => sum + file.hits.length, 0);
