import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

/*
 * Tailwind 4: a bare `rounded` resolves to os's `--radius` (0.5rem); Tailwind 3 gave 0.25rem. The logic module wants the
 * old size, which os's globals call `rounded-sm`. This scans the module's source for a bare `rounded` class token
 * (optionally behind variants, e.g. `hover:rounded`), ignoring comment lines and prose.
 */

const ROOT = __dirname;
const SOURCE = /\.(tsx?|css)$/;
const TEST = /\.test\.tsx?$/;
const COMMENT_LINE = /^\s*(\/\/|\/\*|\*)/;
// `rounded` as a whole class token: not part of `rounded-md`, `foo-rounded`, `.rounded` selectors or a longer word.
const BARE_ROUNDED = /(?<![\w\-./[])(?:[\w\-[\]=&>*]+:)*rounded(?![\w\-])/;

const walk = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? walk(path) : [path];
  });

describe("logic module: no bare `rounded` class", () => {
  it("uses rounded-sm (0.25rem) instead of the bare, now 0.5rem, rounded", () => {
    const offenders = walk(ROOT)
      .filter((file) => SOURCE.test(file) && !TEST.test(file))
      .flatMap((file) =>
        readFileSync(file, "utf8")
          .split("\n")
          .flatMap((line, index) =>
            !COMMENT_LINE.test(line) && BARE_ROUNDED.test(line) ? [`${file.slice(ROOT.length + 1)}:${index + 1}: ${line.trim()}`] : [],
          ),
      );

    expect(offenders).toEqual([]);
  });
});
