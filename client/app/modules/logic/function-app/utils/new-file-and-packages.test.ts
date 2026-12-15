import { describe, expect, it } from "vitest";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { newFileContents, newFilePath } from "@/modules/logic/function-app/utils/new-file";
import { serveRules } from "@/modules/logic/function-app/test-utils/fn-rules";
import { missingPackages } from "@/modules/logic/function-app/components/detail/packages-panel";
import { importLocations } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";

const copy: IWorkingCopy = {
  baseCommitId: null,
  headCommitId: null,
  version: 1,
  behind: false,
  conflicts: [],
  files: [
    { path: "functions/orders/create-order.ts", hash: "1", size: 1, status: "added" },
    { path: "middleware/auth/check-plan.ts", hash: "2", size: 1, status: "added" },
    { path: "lib/index.ts", hash: "3", size: 1, status: "added" },
  ],
};

const CANCEL = "functions/orders/cancel-order.ts";
const FUNCTIONS_ROOT = "functions/";

describe("inline new files", () => {
  it("a function id used in another folder is taken (ids are file names)", () => {
    const taken = "NEW_FILE.TAKEN";
    const functions = FUNCTIONS_ROOT;
    expect(newFilePath(functions, "billing/create-order", copy).problem).toBe(taken);
    expect(newFilePath("middleware/", "check-plan", copy).problem).toBe(taken);
    // Reserved: /api/fn/manage is the Function BE management API.
    expect(newFilePath(functions, "manage", copy).problem).toBe(taken);
  });

  it("builds the path from the folder and the typed name, .ts fixed", () => {
    expect(newFilePath("lib/", "payments/stripe", copy)).toEqual({ path: "lib/payments/stripe.ts", problem: null });
    expect(newFilePath("functions/orders/", "cancel-order.ts", copy)).toEqual({ path: CANCEL, problem: null });
  });

  it("refuses more than 4 folders, a bad function name and + folder without a folder", () => {
    expect(newFilePath("lib/", "a/b/c/d/e/x", copy).problem).toBe("NEW_FILE.TOO_DEEP");
    expect(newFilePath("functions/", "Create_Order", copy).problem).toBe("NEW_FILE.BAD_NAME");
    expect(newFilePath("lib/", "stripe", copy, { needsFolder: true }).problem).toBe("NEW_FILE.NEEDS_FOLDER");
  });

  it("functions/ and middleware/ take as many folders as the service's build allows", () => {
    const restore = serveRules((rules) => ({ ...rules, workspace: { ...rules.workspace, maxSubFolders: 1 } }));
    expect(newFilePath(FUNCTIONS_ROOT, "a/x", copy).problem).toBeNull();
    expect(newFilePath(FUNCTIONS_ROOT, "a/b/x", copy).problem).toBe("NEW_FILE.TOO_DEEP");
    expect(newFilePath("lib/", "a/b/x", copy).problem).toBeNull();
    restore();
  });

  it("a new function also gets its settings file; a middleware is ordered after the others", () => {
    expect(newFileContents(CANCEL, []).map((file) => file.path)).toEqual([
      CANCEL,
      ".blocks/functions/cancel-order.json",
    ]);
    const middleware = newFileContents("middleware/audit.ts", [1, 4]);
    expect(JSON.parse(middleware[1].content)).toEqual({ order: 5, phases: ["before"] });
  });
});

describe("missing packages", () => {
  const code = `import { z } from "zod";
import dayjs from "dayjs";
import { priceOf } from "@lib/pricing";
import fs from "node:fs";
import { get } from "lodash/get";`;

  it("lists imported npm packages that are not installed", () => {
    expect(missingPackages(code, { zod: "3.23.8" })).toEqual(["dayjs", "lodash"]);
  });

  it("finds where a missing package is imported, for the editor marker", () => {
    expect(importLocations(code, ["dayjs", "lodash"])).toEqual([
      { name: "dayjs", line: 2, start: 20, end: 25 },
      { name: "lodash", line: 5, start: 22, end: 28 },
    ]);
  });
});
