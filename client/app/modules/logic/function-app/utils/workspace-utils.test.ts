import { describe, expect, it } from "vitest";
import type { IWorkingCopy, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import { changeCount, fileTree, functionIds, lineDelta, markOf } from "@/modules/logic/function-app/utils/workspace";
import { parseMiddlewareSettings, serializeSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import { packagesIn, secretNamesIn, configNamesIn, envUsesIn } from "@/modules/logic/function-app/utils/code-scan";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";

const FN_A = "functions/a.ts";

const file = (path: string, status: IWorkspaceFile["status"] = "unchanged"): IWorkspaceFile => ({ path, hash: path, size: 1, status });

const copy = (files: IWorkspaceFile[], conflicts: string[] = []): IWorkingCopy => ({
  baseCommitId: "c1",
  headCommitId: "c1",
  version: 3,
  behind: false,
  files,
  conflicts,
});

describe("workspace files", () => {
  it("a file with merge markers shows C even though its status is modified", () => {
    expect(markOf(file("lib/pricing.ts", "modified"), ["lib/pricing.ts"])).toBe("C");
  });

  it("the tree hides OS settings files, but their changes still count for the commit", () => {
    const wc = copy([file(FN_A), file(".blocks/functions/a.json", "modified")]);
    expect(fileTree(wc).flatMap((group) => group.files.map((f) => f.path))).toEqual([FN_A]);
    expect(changeCount(wc)).toBe(1);
  });

  it("a deleted function file is not listed as a function", () => {
    const wc = copy([file(FN_A), file("functions/b.ts", "deleted")]);
    expect(functionIds(wc)).toEqual(["a"]);
  });

  it("counts added and removed lines", () => {
    expect(lineDelta("a\nb\nc", "a\nc\nd\ne")).toEqual({ added: 2, removed: 1 });
  });
});

describe("settings files", () => {
  it("an empty middleware rule writes no field, so it allows any function instead of none", () => {
    const text = serializeSettings({ order: 2, phases: ["before"], match: { functions: { include: [], exclude: ["x"] }, tags: { any: [] } } });
    expect(JSON.parse(text)).toEqual({ order: 2, phases: ["before"], match: { functions: { exclude: ["x"] } } });
  });

  it("order 0 is kept (it is a real position, not an empty value)", () => {
    expect(JSON.parse(serializeSettings({ order: 0, phases: ["error"] })).order).toBe(0);
  });

  it("a function without settings is private and answers HTTP, like the build defaults", () => {
    expect(toFunctionEntry("get-order", {})).toMatchObject({ visibility: "private", triggers: ["http"], name: "get-order" });
  });

  it("a broken middleware file reads as the defaults instead of throwing", () => {
    expect(parseMiddlewareSettings("{ not json")).toEqual({ order: 100, phases: ["before"] });
  });
});

describe("code scan", () => {
  const code = `import { z } from "zod";
import { priceOf } from "@lib/pricing";
import { Client } from "@aws-sdk/client-sqs/dist";
import fs from "node:fs";
const vat = ctx.config.VAT_RATE; const db = ctx.config["DB_NAME"];
const key = await ctx.secrets.get("PAYMENT_API_KEY");`;

  it("finds npm packages, not @lib, relative or node: imports", () => {
    expect(packagesIn(code)).toEqual(["@aws-sdk/client-sqs", "zod"]);
  });

  it("finds config and secret names", () => {
    expect(configNamesIn(code)).toEqual(["DB_NAME", "VAT_RATE"]);
    expect(secretNamesIn(code)).toEqual(["PAYMENT_API_KEY"]);
  });

  it("marks a config without value and a secret functions may not read as not set", () => {
    const uses = envUsesIn(code, { DB_NAME: "orders", VAT_RATE: "" }, []);
    expect(uses.filter((use) => !use.isSet).map((use) => use.name)).toEqual(["VAT_RATE", "PAYMENT_API_KEY"]);
  });
});

describe("errors", () => {
  it("a commit 409 with conflicts is a merge, not a stale version", () => {
    const error = { status: 409, errors: { committed: false, conflicts: ["lib/a.ts"], version: 4 } };
    expect(errorInfo(error).conflicts).toEqual(["lib/a.ts"]);
    expect(isStaleVersion(error)).toBe(false);
  });

  it("a 409 FN_CONFLICT is a stale working copy version", () => {
    expect(isStaleVersion({ status: 409, errors: { code: "FN_CONFLICT", message: "reload" } })).toBe(true);
  });
});
