import type {
  ILanguageImportResult,
  ILanguageImportReview,
  ILanguageImportReviewKey,
  ILanguageImportReviewKeysRequest,
  ILanguageImportReviewKeysResponse,
  ILanguageImportReviewProblem,
  ILanguageImportReviewState,
} from "@/modules/localization/models/language";

/**
 * SPEC20 §7 Example 1 as the server reviews it: project languages en-US and de-DE; module `web` holds
 * `btn.save`; the file changes its de-DE value, adds `app · title`, has a row without a key name, and an
 * it-IT value the project cannot take.
 */
export const exampleReview = (
  overrides: Partial<ILanguageImportReview> = {},
): ILanguageImportReview => ({
  isSuccess: true,
  reviewId: "review-1",
  status: "ready",
  fileId: "file-1",
  createdAt: "2026-12-01T09:00:00Z",
  expiresAt: "2026-12-01T10:00:00Z",
  fileName: "keys.json",
  format: "json",
  contentHash: "hash-1",
  reviewFingerprint: "fingerprint-1",
  summary: {
    totalKeys: 3,
    newKeys: 1,
    changedKeys: 1,
    unchangedKeys: 0,
    blockedKeys: 1,
    newModules: 1,
  },
  modules: [
    {
      moduleName: "app",
      moduleId: null,
      isNew: true,
      newKeys: 1,
      changedKeys: 0,
      unchangedKeys: 0,
      blockedKeys: 0,
    },
    {
      moduleName: "web",
      moduleId: "m1",
      isNew: false,
      newKeys: 0,
      changedKeys: 1,
      unchangedKeys: 0,
      blockedKeys: 1,
    },
  ],
  languages: { imported: ["de-DE", "en-US"], unknown: ["it-IT"] },
  warnings: [{ code: "unknownLanguages", count: 1, samples: [] }],
  errors: {},
  ...overrides,
});

/** `UilmImportPreview`'s answer, and a review's status while the worker analyses it (#305 §7 Example 1). */
export const analysingReview = (
  overrides: Partial<ILanguageImportReviewState> = {},
): ILanguageImportReviewState => ({
  isSuccess: true,
  reviewId: "review-1",
  status: "analysing",
  fileId: "file-1",
  fileName: "keys.json",
  createdAt: "2026-12-01T09:00:00Z",
  ...overrides,
});

/**
 * A review whose analysis refused the file (#305 §7 Example 2): `errorCode`, `problems` and, as a refused
 * preview carries them, `errors.FileId` and `errors.Problems` (JSON).
 */
export const failedReview = (
  errorCode: string,
  problems: ILanguageImportReviewProblem[] = [],
  overrides: Partial<ILanguageImportReviewState> = {},
): ILanguageImportReviewState => ({
  isSuccess: false,
  reviewId: "review-1",
  status: "failed",
  fileId: "file-1",
  fileName: "keys.json",
  createdAt: "2026-12-01T09:00:00Z",
  errorCode,
  problems,
  errors: { FileId: errorCode, Problems: JSON.stringify(problems) },
  ...overrides,
});

/** A review of a file whose keys are all unchanged (SPEC21 §7 Example 6). */
export const unchangedReview = (): ILanguageImportReview =>
  exampleReview({
    reviewId: "review-unchanged",
    summary: {
      totalKeys: 1,
      newKeys: 0,
      changedKeys: 0,
      unchangedKeys: 1,
      blockedKeys: 0,
      newModules: 0,
    },
    modules: [
      {
        moduleName: "web",
        moduleId: "m1",
        isNew: false,
        newKeys: 0,
        changedKeys: 0,
        unchangedKeys: 1,
        blockedKeys: 0,
      },
    ],
    warnings: [],
    languages: { imported: ["de-DE", "en-US"], unknown: [] },
  });

export const exampleReviewKeys: ILanguageImportReviewKey[] = [
  {
    rowIndex: 1,
    moduleName: "web",
    keyName: "btn.save",
    status: "changed",
    reasonCode: null,
    changes: [{ culture: "de-DE", current: "Speichern", incoming: "Sichern" }],
  },
  {
    rowIndex: 2,
    moduleName: "app",
    keyName: "title",
    status: "new",
    reasonCode: null,
    changes: [{ culture: "en-US", current: null, incoming: "Home" }],
  },
  {
    rowIndex: 3,
    moduleName: "web",
    keyName: " ",
    status: "blocked",
    reasonCode: "emptyKeyName",
    changes: [],
  },
];

/** A page of `rows` filtered and paged as the server does (SPEC20 §6.3). */
export const exampleReviewKeysPage = (
  request: ILanguageImportReviewKeysRequest,
  rows: ILanguageImportReviewKey[] = exampleReviewKeys,
): ILanguageImportReviewKeysResponse => {
  const matching = rows.filter(
    (row) =>
      (!request.status || row.status === request.status) &&
      (!request.moduleName || row.moduleName === request.moduleName) &&
      (!request.search || row.keyName.toLowerCase().includes(request.search.toLowerCase())),
  );
  const start = (request.page - 1) * request.pageSize;
  return {
    isSuccess: true,
    totalCount: matching.length,
    page: request.page,
    pageSize: request.pageSize,
    keys: matching.slice(start, start + request.pageSize),
  };
};

/** SPEC20 §7 Example 5's result. */
export const exampleImportResult = (
  overrides: Partial<ILanguageImportResult> = {},
): ILanguageImportResult => ({
  created: 1,
  updated: 1,
  unchanged: 0,
  skipped: 1,
  newModules: 1,
  skippedLanguages: ["it-IT"],
  errorCode: null,
  ...overrides,
});

/** The `language-import-export` notification the worker sends when an import ends (SPEC20 §6.7). */
export const importNotification = (
  correlationId: string,
  isSuccess: boolean,
  result: ILanguageImportResult = exampleImportResult(),
) => ({
  payload: { responseKey: correlationId, responseValue: String(isSuccess) },
  denormalizedPayload: JSON.stringify({
    Message: {
      IsSuccess: isSuccess,
      title: "Uilm Import Completed",
      description: "",
      FileId: "file-1",
      Result: result,
    },
  }),
});

/** The `language-import-export` notification the worker sends when it ends an analysis (#305 §6.4). */
export const reviewNotification = (
  reviewId: string,
  isSuccess: boolean,
  errorCode: string | null = null,
) => ({
  payload: { responseKey: reviewId, responseValue: String(isSuccess) },
  denormalizedPayload: JSON.stringify({
    Message: {
      Kind: "review",
      IsSuccess: isSuccess,
      title: "Uilm Import Review",
      description: isSuccess
        ? "Your import file is ready to review"
        : "Your import file could not be analysed",
      ReviewId: reviewId,
      FileId: "file-1",
      ErrorCode: errorCode,
    },
  }),
});

/** Dispatches an import notification as the notification hub does. */
export const dispatchImportNotification = (detail: unknown) =>
  window.dispatchEvent(new CustomEvent("language-import-export", { detail }));
