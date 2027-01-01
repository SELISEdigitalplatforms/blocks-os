import { describe, expect, it } from "vitest";
import {
  buildApplyRequest,
  emptyChoices,
  fileTree,
  isIncluded,
  reviewCounts,
  todoItems,
  unresolvedConflicts,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import {
  diffParts,
  splitRows,
} from "@/modules/logic/function-app/components/project-transfer/diff-lines";
import type {
  IImportFile,
  IImportPreview,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const PRICE = "lib/price.ts";
const ORDERS = "functions/orders/create-order.ts";
const REPORT = "functions/report.ts";

const file = (path: string, patch: Partial<IImportFile> = {}): IImportFile => ({
  path,
  status: "changed",
  conflict: false,
  additions: 1,
  deletions: 1,
  ...patch,
});

const preview = (patch: Partial<IImportPreview> = {}): IImportPreview => ({
  previewId: "p1",
  expiresAt: "",
  source: {
    kind: "zip",
    label: "Shop API",
    projectName: "Shop API",
    version: "v7",
    fileName: "shop.zip",
    fileCount: 3,
  },
  projectName: "Order Hub",
  draftBaseCommitId: null,
  draftVersion: 3,
  files: [
    file(PRICE),
    file(ORDERS, { conflict: true }),
    file(REPORT, { status: "onlyHere", additions: 0, deletions: 0 }),
  ],
  packages: [
    { name: "zod", kind: "add", here: null, incoming: "3.23.8" },
    { name: "date-fns", kind: "older", here: "4.1.0", incoming: "3.6.0" },
  ],
  settings: [
    {
      functionId: "refund",
      isNew: true,
      changes: [],
      accessBefore: null,
      accessAfter: "permission:fn::refund::call",
      accessLooser: false,
      newPermission: "fn::refund::call",
    },
    {
      functionId: "list-orders",
      isNew: false,
      changes: ["access"],
      accessBefore: "signed-in",
      accessAfter: "public",
      accessLooser: true,
      newPermission: null,
    },
  ],
  names: [
    { name: "COUPON_TTL", kind: "config", missing: true },
    { name: "API_URL", kind: "config", missing: false },
    { name: "REFUND_KEY", kind: "secret", missing: true },
  ],
  ...patch,
});

describe("transfer logic", () => {
  it("ImportStaysBlocked_UntilEveryConflictHasAResolution", () => {
    const choices = emptyChoices();

    expect(unresolvedConflicts(preview(), choices).map((f) => f.path)).toEqual([ORDERS]);
    expect(
      unresolvedConflicts(preview(), { ...choices, resolutions: { [ORDERS]: "mine" } }),
    ).toEqual([]);
  });

  it("FilesOnlyHere_AreKeptByDefault_AndRemovedOnlyWithTheOption", () => {
    const onlyHere = preview().files[2];

    expect(isIncluded(onlyHere, emptyChoices())).toBe(false);
    expect(isIncluded(onlyHere, { ...emptyChoices(), removeOnlyHere: true })).toBe(true);
    expect(
      isIncluded(onlyHere, {
        ...emptyChoices(),
        removeOnlyHere: true,
        excluded: new Set([REPORT]),
      }),
    ).toBe(false);
  });

  it("ApplyRequest_CarriesIncludeResolutionsAndPackageDefaults_OlderIsNotTaken", () => {
    const choices = {
      ...emptyChoices(),
      excluded: new Set([PRICE]),
      resolutions: { [ORDERS]: "both" as const },
    };

    const request = buildApplyRequest(preview(), choices);

    expect(request.files).toContainEqual({ path: PRICE, include: false });
    expect(request.files).toContainEqual({ path: ORDERS, include: true, resolution: "both" });
    expect(request.packages).toEqual([
      { name: "zod", take: true },
      { name: "date-fns", take: false },
    ]);
    expect(
      buildApplyRequest(preview(), { ...choices, packages: { "date-fns": true } }).packages[1],
    ).toEqual({ name: "date-fns", take: true });
  });

  it("Counts_SplitConflictsFromNewAndChanged", () => {
    expect(reviewCounts(preview().files)).toEqual({
      total: 3,
      additions: 2,
      deletions: 2,
      added: 0,
      changed: 1,
      onlyHere: 1,
      conflicts: 1,
    });
  });

  it("Tree_ListsFoldersOnce_AndTheFilterKeepsMatchingFilesWithTheirFolders", () => {
    expect(fileTree(preview().files, "").map((row) => row.key)).toEqual([
      "functions/",
      "functions/orders/",
      ORDERS,
      REPORT,
      "lib/",
      PRICE,
    ]);
    expect(fileTree(preview().files, "PRICE").map((row) => row.key)).toEqual(["lib/", PRICE]);
  });

  it("Todos_ListEditsMissingNamesNewPermissionsAndAccessToCheck", () => {
    const result = {
      version: 4,
      added: 0,
      changed: 1,
      removed: 0,
      conflictsResolved: 1,
      toEdit: [ORDERS],
      packages: ["zod"],
      findings: 0,
    };

    expect(todoItems(preview(), result)).toEqual([
      { kind: "edit", path: ORDERS },
      { kind: "config", name: "COUPON_TTL" },
      { kind: "secret", name: "REFUND_KEY" },
      { kind: "permission", name: "fn::refund::call", functionId: "refund" },
      { kind: "access", functionId: "list-orders" },
    ]);
  });
});

describe("split diff", () => {
  it("PairsAChangedLineSideBySide_AndKeepsAddedLinesOneSided", () => {
    const rows = splitRows("a\nb\nc\n", "a\nB\nc\nd\n");

    expect(rows.map((row) => row.kind)).toEqual(["same", "mod", "same", "add"]);
    expect(rows[1]).toMatchObject({ left: 2, right: 2, leftText: "b", rightText: "B" });
    expect(rows[3]).toMatchObject({ left: null, right: 4, rightText: "d" });
  });

  it("HidesLongUnchangedRunsBehindAGap_ThatExpands", () => {
    const before = Array.from({ length: 20 }, (_, i) => `line ${i}`).join("\n");
    const after = before.replace("line 15", "changed");
    const rows = splitRows(before, after);

    const closed = diffParts(rows, new Set());
    expect(closed[0]).toEqual({ kind: "gap", start: 0, count: 12 });
    expect(closed[1]).toMatchObject({ kind: "hunk", header: "@@ -13,8 +13,8 @@" });

    const opened = diffParts(rows, new Set([0]));
    expect(opened).toHaveLength(1);
    expect(opened[0]).toMatchObject({ kind: "hunk", header: "@@ -1,20 +1,20 @@" });
  });

  it("ShowsAShortUnchangedRunInsteadOfAGap", () => {
    const linesWith = (between: number) =>
      ["a", ...Array.from({ length: between }, (_, i) => `same ${i}`), "z"].join("\n");
    const partsFor = (between: number) => {
      const before = linesWith(between);
      return diffParts(splitRows(before, before.replace(/^a/, "A").replace(/z$/, "Z")), new Set());
    };

    // 3 context lines on each side of the two changes, then 3 or 4 more between them.
    expect(partsFor(9).map((part) => part.kind)).toEqual(["hunk"]);
    expect(partsFor(10).map((part) => part.kind)).toEqual(["hunk", "gap", "hunk"]);
  });
});
