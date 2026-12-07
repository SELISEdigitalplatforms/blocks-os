import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative, resolve, sep } from "node:path";
import { describe, expect, it } from "vitest";
import { CLIENT_TYPE_FILES } from "@/modules/logic/function-app/constants/client-types";

/** The vendored client build of blocks-functions (checked out next to this repo, or BLOCKS_FUNCTIONS_DIR). */
const VENDORED_LIB = join(process.env.BLOCKS_FUNCTIONS_DIR ?? resolve(process.cwd(), "../../blocks-functions"), "vendor/blocks-client/lib");

const walk = (dir: string): string[] =>
  readdirSync(dir)
    .sort((a, b) => a.localeCompare(b))
    .flatMap((name) => {
      const path = join(dir, name);
      return statSync(path).isDirectory() ? walk(path) : [path];
    });

describe("Blocks client types (ctx.blocks)", () => {
  it("HasTheClientEntryAndEveryClientFile", () => {
    const names = Object.keys(CLIENT_TYPE_FILES);
    expect(names).toContain("index.d.ts");
    expect(names).toContain("client.d.ts");
    expect(names.length).toBeGreaterThan(20);
  });

  it.skipIf(!existsSync(VENDORED_LIB))("MatchesTheVendoredClientOfBlocksFunctions_ExactlyFileForFile", () => {
    const vendored = Object.fromEntries(
      walk(VENDORED_LIB)
        .filter((file) => file.endsWith(".d.ts"))
        .map((file) => [relative(VENDORED_LIB, file).split(sep).join("/"), readFileSync(file, "utf8")]),
    );
    expect(CLIENT_TYPE_FILES).toEqual(vendored);
  });
});
