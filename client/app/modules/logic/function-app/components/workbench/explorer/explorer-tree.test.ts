import { describe, expect, it, vi } from "vitest";
import { buildExplorerTree, visibleRows, type IExplorerFolder } from "@/modules/logic/function-app/components/workbench/explorer/explorer-tree";
const applyChanges = vi.hoisted(() => vi.fn());
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: { applyChanges } }));

import { moveFiles, planDelete, planMove, renameTarget } from "@/modules/logic/function-app/components/workbench/explorer/explorer-moves";
import type { IWorkingCopy, WorkspaceFileStatus } from "@/modules/logic/function-app/types/function-app.types";

const copy = (files: [string, WorkspaceFileStatus?][], conflicts: string[] = []): IWorkingCopy => ({
  baseCommitId: "base",
  headCommitId: "base",
  version: 1,
  behind: false,
  conflicts,
  files: files.map(([path, status = "unchanged"]) => ({ path, hash: path, size: 1, status })),
});

const CREATE_ORDER = "functions/orders/create-order.ts";
const NIGHTLY = "functions/nightly-report.ts";

const WORKSPACE = copy([
  [CREATE_ORDER, "modified"],
  [NIGHTLY],
  ["middleware/auth/check-plan.ts", "added"],
  ["lib/db.ts", "deleted"],
  ["init.ts"],
  ["package.json"],
  [".blocks/functions/create-order.json"],
  [".blocks/functions/nightly-report.json"],
]);

const A_TS = "functions/a.ts";
const B_TS = "functions/b.ts";
const A_JSON = ".blocks/functions/a.json";
const B_JSON = ".blocks/functions/b.json";

const names = (nodes: { name: string }[]) => nodes.map((node) => node.name);

describe("explorer tree", () => {
  it("ShowsTheThreeFoldersAndRootFiles_NotSettingsOrPackageJson", () => {
    expect(names(buildExplorerTree(WORKSPACE))).toEqual(["functions", "middleware", "lib", "init.ts"]);
  });

  it("FixedFoldersShow_EvenWhenEmpty", () => {
    expect(names(buildExplorerTree(copy([])))).toEqual(["functions", "middleware", "lib"]);
  });

  it("SubFoldersComeBeforeFiles", () => {
    const functions = buildExplorerTree(WORKSPACE)[0] as IExplorerFolder;
    expect(names(functions.children)).toEqual(["orders", "nightly-report.ts"]);
  });

  it("FolderCarriesTheStrongestMarkInside_ConflictFirst", () => {
    const tree = buildExplorerTree(copy([["lib/a.ts", "added"], ["lib/b.ts", "modified"]]));
    expect((tree[2] as IExplorerFolder).mark).toBe("M");
    const conflicted = buildExplorerTree(copy([["lib/a.ts", "modified"], ["lib/b.ts"]], ["lib/b.ts"]));
    expect((conflicted[2] as IExplorerFolder).mark).toBe("C");
  });

  it("DeletedFiles_AreNotListed", () => {
    const lib = buildExplorerTree(WORKSPACE)[2] as IExplorerFolder;
    expect(lib.children).toEqual([]);
    expect(lib.mark).toBeNull();
  });

  it("ARenamedFile_ShowsR_AndItsOldPathIsNotListed", () => {
    const renamed: IWorkingCopy = {
      ...copy([]),
      files: [
        { path: "functions/old-name.ts", hash: "same", size: 1, status: "deleted" },
        { path: "functions/new-name.ts", hash: "same", size: 1, status: "added" },
      ],
    };
    const functions = buildExplorerTree(renamed)[0] as IExplorerFolder;
    expect(functions.children).toEqual([expect.objectContaining({ name: "new-name.ts", mark: "R" })]);
    expect(functions.mark).toBe("R");
  });

  it("CollapsedFolders_HideTheirChildren", () => {
    const rows = visibleRows(buildExplorerTree(WORKSPACE), new Set(["functions/"]));
    expect(rows.map((row) => [row.node.name, row.depth])).toEqual([
      ["functions", 0],
      ["orders", 1],
      ["nightly-report.ts", 1],
      ["middleware", 0],
      ["lib", 0],
      ["init.ts", 0],
    ]);
  });
});

describe("explorer rename and delete", () => {
  it("RenamingAFunction_TakesItsSettingsFileAlong", () => {
    expect(planMove(WORKSPACE, NIGHTLY, "functions/daily-report.ts")).toEqual([
      { from: NIGHTLY, to: "functions/daily-report.ts" },
      { from: ".blocks/functions/nightly-report.json", to: ".blocks/functions/daily-report.json" },
    ]);
  });

  it("MovingAFolder_KeepsFunctionNames_SoSettingsStay", () => {
    expect(planMove(WORKSPACE, "functions/orders/", "functions/shop/")).toEqual([
      { from: CREATE_ORDER, to: "functions/shop/create-order.ts" },
    ]);
  });

  it("DeletingAFunction_AlsoDeletesItsSettingsFile", () => {
    expect(planDelete(WORKSPACE, "functions/orders/")).toEqual([CREATE_ORDER, ".blocks/functions/create-order.json"]);
  });

  it("Rename_RefusesAFunctionNameAlreadyUsedInAnotherFolder", () => {
    expect(renameTarget(WORKSPACE, NIGHTLY, "create-order").problem).toBe("NEW_FILE.TAKEN");
  });

  it("Rename_RefusesBadNames_AndTreatsTheSameNameAsNoChange", () => {
    expect(renameTarget(WORKSPACE, NIGHTLY, "Bad Name").problem).toBe("NEW_FILE.BAD_NAME");
    expect(renameTarget(WORKSPACE, NIGHTLY, "nightly-report")).toEqual({ path: null, problem: null });
  });

  it("RenameFolder_RefusesANameAnotherFolderUses", () => {
    const workspace = copy([["lib/a/x.ts"], ["lib/b/y.ts"]]);
    expect(renameTarget(workspace, "lib/a/", "b").problem).toBe("NEW_FILE.TAKEN");
    expect(renameTarget(workspace, "lib/a/", "c")).toEqual({ path: "lib/c/", problem: null });
  });
});

describe("explorer actions file", () => {
  it("ListsDotBlocksActionsJson_ButNotTheFunctionSettingsFiles", () => {
    const actions = ".blocks/actions.json";
    const tree = buildExplorerTree(copy([[actions], [A_JSON], [".blocks/middleware/m.json"], ["init.ts"]]));
    const rootFiles = tree.filter((node) => node.type === "file").map((node) => node.path);
    expect(rootFiles).toEqual(expect.arrayContaining([actions, "init.ts"]));
    expect(rootFiles).not.toContain(A_JSON);
    expect(rootFiles).not.toContain(".blocks/middleware/m.json");
  });
});

describe("moveFiles", () => {
  it("SendsOneChangesCallWithMoveOps_AndReturnsTheNewVersion", async () => {
    applyChanges.mockResolvedValue({ version: 9, findings: [] });
    const version = await moveFiles(
      [
        { from: A_TS, to: B_TS },
        { from: A_JSON, to: B_JSON },
      ],
      8,
    );
    expect(version).toBe(9);
    expect(applyChanges).toHaveBeenCalledTimes(1);
    expect(applyChanges).toHaveBeenCalledWith(
      [
        { op: "move", path: A_TS, to: B_TS },
        { op: "move", path: A_JSON, to: B_JSON },
      ],
      8,
    );
  });
});
