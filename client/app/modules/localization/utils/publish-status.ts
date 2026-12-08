import type {
  IBlocksLanguageKey,
  IGetLocalizationTimelineResponse,
  ILocalizationTimelineEntry,
} from "@/modules/localization/models/language";

export const PUBLISHED_LOG_FROM = "Published";
export const PUBLISH_FAILED_LOG_FROM = "PublishFailed";
export const PUBLISH_LOG_FROM_VALUES = [PUBLISHED_LOG_FROM, PUBLISH_FAILED_LOG_FROM];

/** Single-key saves whose only change may be routes or glossary tags (no file content). */
const SAVE_LOG_FROM_VALUES = new Set(["KeyController.Save", "KeyController.BulkSave"]);

export interface LastPublished {
  at: string;
  by: string;
}

export type PublishStatus =
  | { kind: "unknown" }
  | { kind: "publishing" }
  | { kind: "failed"; lastPublished?: LastPublished }
  | { kind: "pending"; lastPublished?: LastPublished }
  | { kind: "clean"; lastPublished?: LastPublished };

export type PublishStatusKind = PublishStatus["kind"];

export interface PublishStatusInput {
  /** A publish started in this tab is still inside its poll window and has not finished yet. */
  isPublishing: boolean;
  /** Either status query is loading or failed. */
  isUnavailable: boolean;
  /** The newest `Published` or `PublishFailed` operation, or null when there is none. */
  latest: ILocalizationTimelineEntry | null;
  /** The newest `Published` operation, or null when there is none. */
  lastPublished: ILocalizationTimelineEntry | null;
  /** Operations other than publishes since `lastPublished` (or all, when never published). */
  changesSince: IGetLocalizationTimelineResponse | null;
  /** ISO time of the earliest module or language change recorded in this browser, if any. */
  structureChangeAt: string | null;
}

const toTime = (value: string | null | undefined): number => {
  if (!value) return Number.NaN;
  const time = Date.parse(value);
  return Number.isNaN(time) ? Number.NaN : time;
};

const sameText = (a: string | null | undefined, b: string | null | undefined) =>
  (a ?? "") === (b ?? "");

const resourceMap = (key: IBlocksLanguageKey) =>
  new Map((key.resources ?? []).map((resource) => [resource.culture, resource.value ?? ""]));

const sameFileContent = (previous: IBlocksLanguageKey, current: IBlocksLanguageKey): boolean => {
  if (!sameText(previous.keyName, current.keyName)) return false;
  if (!sameText(previous.moduleId, current.moduleId)) return false;
  const before = resourceMap(previous);
  const after = resourceMap(current);
  if (before.size !== after.size) return false;
  for (const [culture, value] of after) {
    if (!before.has(culture) || before.get(culture) !== value) return false;
  }
  return true;
};

/** The row an import leaves when it succeeded and wrote no key. */
const IMPORT_NO_CHANGE_LOG_FROM = "UilmImport.NoChange";

/**
 * An import that changed no keys, or a single-key save that changed nothing the language files hold
 * (only routes or glossary tags). Anything that can't be proven unchanged counts as a change, so a
 * real edit is never hidden.
 */
export const isIgnorableOperation = (operation: ILocalizationTimelineEntry): boolean =>
  operation.logFrom === IMPORT_NO_CHANGE_LOG_FROM ||
  (SAVE_LOG_FROM_VALUES.has(operation.logFrom) &&
    operation.affectedKeysCount === 1 &&
    !!operation.currentData &&
    !!operation.previousData &&
    sameFileContent(operation.previousData, operation.currentData));

const toLastPublished = (entry: ILocalizationTimelineEntry | null): LastPublished | undefined =>
  entry ? { at: entry.createDate, by: entry.userName } : undefined;

/** True when `markerAt` is later than the last publish (or nothing was ever published). */
export const isMarkerPending = (markerAt: string | null, lastPublishedAt: string | undefined) => {
  if (!markerAt) return false;
  const marker = toTime(markerAt);
  if (Number.isNaN(marker)) return false;
  const published = toTime(lastPublishedAt);
  return Number.isNaN(published) || marker >= published;
};

const hasPendingOperations = (
  changesSince: IGetLocalizationTimelineResponse,
  lastPublishedAt: string | undefined,
): boolean => {
  const operations = changesSince.operations ?? [];
  // More than one page: treated as pending without looking further.
  if (changesSince.totalCount > operations.length) return true;
  const published = toTime(lastPublishedAt);
  return operations.some((operation) => {
    // The server's start date is inclusive; an operation stamped with the publish time is covered by it.
    if (!Number.isNaN(published) && toTime(operation.createDate) <= published) return false;
    return !isIgnorableOperation(operation);
  });
};

/** The publish status shown on "Publish Changes" (SPEC19 §6 rules, applied in order). */
export const derivePublishStatus = (input: PublishStatusInput): PublishStatus => {
  if (input.isPublishing) return { kind: "publishing" };
  if (input.isUnavailable || !input.changesSince) return { kind: "unknown" };

  const lastPublished = toLastPublished(input.lastPublished);

  if (input.latest?.logFrom === PUBLISH_FAILED_LOG_FROM) {
    const failedAt = toTime(input.latest.createDate);
    const publishedAt = toTime(lastPublished?.at);
    if (Number.isNaN(publishedAt) || failedAt >= publishedAt) {
      return { kind: "failed", lastPublished };
    }
  }

  if (
    hasPendingOperations(input.changesSince, lastPublished?.at) ||
    isMarkerPending(input.structureChangeAt, lastPublished?.at)
  ) {
    return { kind: "pending", lastPublished };
  }

  return { kind: "clean", lastPublished };
};
