import { describe, expect, it } from "vitest";
import { countHits, MAX_HITS_PER_FILE, searchFiles } from "@/modules/logic/function-app/components/search-view/search-model";

const FILES = new Map([
  ["functions/b.ts", "const x = 1;\n    const Total = x + 1;\nreturn total;"],
  ["functions/a.ts", "// nothing here"],
  ["lib/c.ts", "total();"],
]);

describe("searchFiles", () => {
  it("FindsLinesInPathOrder_IgnoringCaseByDefault_WithTheMatchInsideTheTrimmedText", () => {
    const results = searchFiles(FILES, "total");
    expect(results.map((file) => file.path)).toEqual(["functions/b.ts", "lib/c.ts"]);
    expect(results[0].hits.map((hit) => hit.line)).toEqual([2, 3]);
    const hit = results[0].hits[0];
    expect(hit.text.slice(hit.start, hit.end)).toBe("Total");
    expect(hit.column).toBe(11);
    expect(countHits(results)).toBe(3);
  });

  it("CaseSensitive_KeepsOnlyExactCase", () => {
    expect(countHits(searchFiles(FILES, "Total", true))).toBe(1);
  });

  it("OneLetterOrBlank_FindsNothing_AndAHugeFileIsCapped", () => {
    expect(searchFiles(FILES, "t")).toEqual([]);
    expect(searchFiles(FILES, "   ")).toEqual([]);
    const big = new Map([["x.ts", "needle\n".repeat(500)]]);
    expect(searchFiles(big, "needle")[0].hits).toHaveLength(MAX_HITS_PER_FILE);
  });
});
