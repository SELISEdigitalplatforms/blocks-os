import { describe, expect, it } from "vitest";
import type {
  IBlocksLanguageKey,
  ILocalizationTimelineEntry,
} from "@/modules/localization/models/language";
import {
  derivePublishStatus,
  isIgnorableOperation,
  isMarkerPending,
  type PublishStatusInput,
} from "./publish-status";

const key = (overrides: Partial<IBlocksLanguageKey> = {}): IBlocksLanguageKey => ({
  itemId: "k1",
  keyName: "greeting",
  moduleId: "m1",
  resources: [{ culture: "de-DE", value: "Hallo" }],
  routes: [],
  glossaryIds: [],
  isPartiallyTranslated: false,
  lastUpdateDate: "",
  createDate: "",
  context: "",
  ...overrides,
});

const op = (overrides: Partial<ILocalizationTimelineEntry> = {}): ILocalizationTimelineEntry => ({
  operationId: "op",
  logFrom: "KeyController.Save",
  userName: "Asha",
  userId: "u1",
  createDate: "2026-12-01T10:05:00Z",
  affectedKeysCount: 1,
  ...overrides,
});

const published = op({
  operationId: "pub",
  logFrom: "Published",
  createDate: "2026-12-01T10:00:00Z",
  affectedKeysCount: 3,
});

const input = (overrides: Partial<PublishStatusInput> = {}): PublishStatusInput => ({
  isPublishing: false,
  isUnavailable: false,
  latest: published,
  lastPublished: published,
  changesSince: { totalCount: 0, operations: [] },
  structureChangeAt: null,
  ...overrides,
});

const lastPublished = { at: "2026-12-01T10:00:00Z", by: "Asha" };

describe("utils/publish-status — derivePublishStatus", () => {
  it("rule 1: a running publish started here is 'publishing', before anything else", () => {
    expect(derivePublishStatus(input({ isPublishing: true, isUnavailable: true }))).toEqual({
      kind: "publishing",
    });
  });

  it("rule 2: a loading or failed status query is 'unknown' (C1)", () => {
    expect(derivePublishStatus(input({ isUnavailable: true }))).toEqual({ kind: "unknown" });
    expect(derivePublishStatus(input({ changesSince: null }))).toEqual({ kind: "unknown" });
  });

  it("example 1: never published and nothing changed is 'clean' with no last publish", () => {
    expect(derivePublishStatus(input({ latest: null, lastPublished: null }))).toEqual({
      kind: "clean",
      lastPublished: undefined,
    });
  });

  it("example 2: a value edit after the publish is 'pending' (H4)", () => {
    const edit = op({
      previousData: key({ resources: [{ culture: "de-DE", value: "Hallo" }] }),
      currentData: key({ resources: [{ culture: "de-DE", value: "Hallo!" }] }),
    });
    expect(
      derivePublishStatus(input({ changesSince: { totalCount: 1, operations: [edit] } })),
    ).toEqual({ kind: "pending", lastPublished });
  });

  it("example 3: a glossary-only save is ignorable, so the status stays 'clean' (C3)", () => {
    const glossaryOnly = op({
      previousData: key({ glossaryIds: [] }),
      currentData: key({ glossaryIds: ["g1"] }),
    });
    expect(
      derivePublishStatus(input({ changesSince: { totalCount: 1, operations: [glossaryOnly] } })),
    ).toEqual({ kind: "clean", lastPublished });
  });

  it("example 4 / rule 3: a PublishFailed newer than the last Published is 'failed' (C2)", () => {
    const failed = op({ logFrom: "PublishFailed", createDate: "2026-12-01T11:00:00Z" });
    expect(
      derivePublishStatus(
        input({
          latest: failed,
          changesSince: { totalCount: 5, operations: [op(), op(), op(), op(), op()] },
        }),
      ),
    ).toEqual({ kind: "failed", lastPublished });
  });

  it("rule 3: a PublishFailed with no Published at all is 'failed'", () => {
    const failed = op({ logFrom: "PublishFailed" });
    expect(derivePublishStatus(input({ latest: failed, lastPublished: null }))).toEqual({
      kind: "failed",
      lastPublished: undefined,
    });
  });

  it("C4: more operations than the page returned is 'pending' without looking at them", () => {
    const glossaryOnly = op({ previousData: key(), currentData: key({ glossaryIds: ["g1"] }) });
    expect(
      derivePublishStatus(input({ changesSince: { totalCount: 21, operations: [glossaryOnly] } })),
    ).toEqual({ kind: "pending", lastPublished });
  });

  it("C13: an operation stamped with the publish's own time is not pending", () => {
    const sameTime = op({ createDate: published.createDate, logFrom: "KeyController.Delete" });
    expect(
      derivePublishStatus(input({ changesSince: { totalCount: 1, operations: [sameTime] } })),
    ).toEqual({ kind: "clean", lastPublished });
  });

  it("example 5 / H8: a browser marker after the last publish is 'pending'", () => {
    expect(derivePublishStatus(input({ structureChangeAt: "2026-12-01T12:00:00Z" }))).toEqual({
      kind: "pending",
      lastPublished,
    });
  });

  it("example 5 / H10: a publish newer than the marker covers it", () => {
    const newer = { ...published, createDate: "2026-12-01T12:03:00Z" };
    expect(
      derivePublishStatus(
        input({ latest: newer, lastPublished: newer, structureChangeAt: "2026-12-01T12:00:00Z" }),
      ),
    ).toEqual({ kind: "clean", lastPublished: { at: "2026-12-01T12:03:00Z", by: "Asha" } });
  });

  it("a never-published project with changes is 'pending' with no last publish", () => {
    expect(
      derivePublishStatus(
        input({
          latest: null,
          lastPublished: null,
          changesSince: { totalCount: 1, operations: [op({ logFrom: "KeyController.Create" })] },
        }),
      ),
    ).toEqual({ kind: "pending", lastPublished: undefined });
  });
});

describe("utils/publish-status — isIgnorableOperation", () => {
  it("ignores a single-key Save or BulkSave with unchanged name, module and values", () => {
    const base = { previousData: key({ routes: ["/a"] }), currentData: key({ routes: ["/b"] }) };
    expect(isIgnorableOperation(op(base))).toBe(true);
    expect(isIgnorableOperation(op({ ...base, logFrom: "KeyController.BulkSave" }))).toBe(true);
  });

  it.each([
    [
      "another log source",
      op({ logFrom: "KeyController.Create", previousData: key(), currentData: key() }),
    ],
    ["more than one key", op({ affectedKeysCount: 2, previousData: key(), currentData: key() })],
    ["no snapshots", op()],
    ["a renamed key", op({ previousData: key(), currentData: key({ keyName: "hello" }) })],
    ["a moved key", op({ previousData: key(), currentData: key({ moduleId: "m2" }) })],
    [
      "an added culture",
      op({
        previousData: key(),
        currentData: key({
          resources: [
            { culture: "de-DE", value: "Hallo" },
            { culture: "fr-FR", value: "Salut" },
          ],
        }),
      }),
    ],
  ])("never hides %s", (_label, operation) => {
    expect(isIgnorableOperation(operation)).toBe(false);
  });
});

describe("utils/publish-status — import that changed no keys (#304 C10)", () => {
  const noChangeImport = op({
    operationId: "imp",
    logFrom: "UilmImport.NoChange",
    affectedKeysCount: 1,
  });

  it("ignores a UilmImport.NoChange operation", () => {
    expect(isIgnorableOperation(noChangeImport)).toBe(true);
  });

  it("stays clean when the only operation since the publish is a no-change import", () => {
    expect(
      derivePublishStatus(input({ changesSince: { totalCount: 1, operations: [noChangeImport] } })),
    ).toEqual({ kind: "clean", lastPublished });
  });

  it("is still pending after an import that wrote keys", () => {
    const update = op({ operationId: "imp2", logFrom: "UilmImport.Update", affectedKeysCount: 50 });
    expect(isIgnorableOperation(update)).toBe(false);
    expect(
      derivePublishStatus(
        input({ changesSince: { totalCount: 2, operations: [noChangeImport, update] } }),
      ),
    ).toEqual({ kind: "pending", lastPublished });
  });
});

describe("utils/publish-status — isMarkerPending", () => {
  it("is pending when the marker is newer than the last publish, or nothing was published", () => {
    expect(isMarkerPending("2026-12-01T12:00:00Z", "2026-12-01T10:00:00Z")).toBe(true);
    expect(isMarkerPending("2026-12-01T12:00:00Z", undefined)).toBe(true);
  });

  it("is covered by a later publish, and ignores a missing or broken marker", () => {
    expect(isMarkerPending("2026-12-01T09:00:00Z", "2026-12-01T10:00:00Z")).toBe(false);
    expect(isMarkerPending(null, "2026-12-01T10:00:00Z")).toBe(false);
    expect(isMarkerPending("not a date", undefined)).toBe(false);
  });
});
