import { http, HttpResponse, type JsonBodyType } from "msw";
import { LANGUAGE_KEY_ENDPOINTS } from "@/modules/localization/constants/endpoint.constant";
import type {
  IImportFile,
  ILanguageImportReviewKeysRequest,
} from "@/modules/localization/models/language";
import {
  analysingReview,
  exampleReview,
  exampleReviewKeysPage,
} from "@/modules/localization/test-utils/helpers/import-result";

// ─── Step-wise key import (SPEC20 §6.2–§6.6) ─────────────────────────────────────

const ESCAPED_SLASH = String.raw`\/`;

// The patterns are built only from the endpoint constants, never from input. Replacing the RegExp
// with an MSW path string would change which request URLs match, so the rule is suppressed here.
const endsWith = (path: string) => {
  const escapedPath = path.replaceAll("/", ESCAPED_SLASH);
  return new RegExp(`${escapedPath}$`); // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
};

export const UILM_IMPORT_PREVIEW_PATTERN = endsWith(LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT_PREVIEW);
export const UILM_IMPORT_REVIEW_KEYS_PATTERN = endsWith(
  LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT_REVIEW_KEYS,
);
export const UILM_IMPORT_PATTERN = endsWith(LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT);
export const UILM_IMPORT_REVIEW_PATTERN = endsWith(LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT_REVIEW);
export const UILM_IMPORT_OPEN_REVIEW_PATTERN = endsWith(
  LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT_OPEN_REVIEW,
);
export const UILM_IMPORT_CANCEL_REVIEW_PATTERN = endsWith(
  LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT_CANCEL_REVIEW,
);

type Reply = { status?: number; body: JsonBodyType };

/** The `{ isSuccess:false, errors:{ <field>: <CODE> } }` body of a refused import request. */
export const importErrorBody = (
  code: string,
  field = "FileId",
  problems?: { row: number | null; message: string }[],
): JsonBodyType => ({
  isSuccess: false,
  errors: problems ? { [field]: code, problems } : { [field]: code },
});

/** `POST /Key/UilmImportPreview`; answers `analysing` (#305 §6.3); records each request body in `calls`. */
export const uilmImportPreviewHandler = (
  reply: (body: { fileId: string }) => Reply = (body) => ({
    body: analysingReview({ fileId: body.fileId }),
  }),
  calls: { fileId: string }[] = [],
) =>
  http.post(UILM_IMPORT_PREVIEW_PATTERN, async ({ request }) => {
    const body = (await request.json()) as { fileId: string };
    calls.push(body);
    const { status = 200, body: response } = reply(body);
    return HttpResponse.json(response, { status });
  });

/** `POST /Key/UilmImportReviewKeys`; records each request body in `calls`. */
export const uilmImportReviewKeysHandler = (
  reply: (body: ILanguageImportReviewKeysRequest) => Reply = (body) => ({
    body: exampleReviewKeysPage(body),
  }),
  calls: ILanguageImportReviewKeysRequest[] = [],
) =>
  http.post(UILM_IMPORT_REVIEW_KEYS_PATTERN, async ({ request }) => {
    const body = (await request.json()) as ILanguageImportReviewKeysRequest;
    calls.push(body);
    const { status = 200, body: response } = reply(body);
    return HttpResponse.json(response, { status });
  });

/** `POST /Key/UilmImportReview`; answers the review `ready` by default; records each request body. */
export const uilmImportReviewHandler = (
  reply: (body: { reviewId: string }) => Reply = (body) => ({
    body: exampleReview({ reviewId: body.reviewId }),
  }),
  calls: { reviewId: string }[] = [],
) =>
  http.post(UILM_IMPORT_REVIEW_PATTERN, async ({ request }) => {
    const body = (await request.json()) as { reviewId: string };
    calls.push(body);
    const { status = 200, body: response } = reply(body);
    return HttpResponse.json(response, { status });
  });

/** `POST /Key/UilmImportOpenReview`; answers 404 REVIEW_NOT_FOUND (no open review) by default. */
export const uilmImportOpenReviewHandler = (
  reply: () => Reply = () => ({
    status: 404,
    body: importErrorBody("REVIEW_NOT_FOUND", "ReviewId"),
  }),
  calls: unknown[] = [],
) =>
  http.post(UILM_IMPORT_OPEN_REVIEW_PATTERN, async ({ request }) => {
    calls.push(await request.json());
    const { status = 200, body: response } = reply();
    return HttpResponse.json(response, { status });
  });

/** `POST /Key/UilmImportCancelReview`; answers 200 by default; records each request body in `calls`. */
export const uilmImportCancelReviewHandler = (
  reply: (body: { reviewId: string }) => Reply = () => ({ body: { isSuccess: true } }),
  calls: { reviewId: string }[] = [],
) =>
  http.post(UILM_IMPORT_CANCEL_REVIEW_PATTERN, async ({ request }) => {
    const body = (await request.json()) as { reviewId: string };
    calls.push(body);
    const { status = 200, body: response } = reply(body);
    return HttpResponse.json(response, { status });
  });

/** `POST /Key/UilmImport`; records each request body in `calls`. */
export const uilmImportHandler = (
  reply: (body: IImportFile) => Reply = () => ({ body: { isSuccess: true, errors: null } }),
  calls: IImportFile[] = [],
) =>
  http.post(UILM_IMPORT_PATTERN, async ({ request }) => {
    const body = (await request.json()) as IImportFile;
    calls.push(body);
    const { status = 200, body: response } = reply(body);
    return HttpResponse.json(response, { status });
  });

// ─── Older handlers below: unreferenced, kept commented pending review ──────────
// DEADCODE 2026-07-29: unreferenced by any test, setup file, or vitest alias; whole file commented pending review
// import { http, HttpResponse, type JsonBodyType } from "msw";
// import {
//   LANGUAGE_ASSISTANT_ENDPOINTS,
//   LANGUAGE_ENDPOINTS,
//   LANGUAGE_KEY_ENDPOINTS,
//   LANGUAGE_MODULE_ENDPOINTS,
// } from "@/modules/localization/constants/endpoint.constant";
// import {
//   mockLanguageKeysResponse,
//   mockBlocksLanguageKey,
//   mockLanguageConfigList,
//   mockSuccessResponse,
//   mockDeleteSuccessResponse,
//   mockRollbackResponse,
//   mockGetTimelineResponse,
//   mockGetExportHistory,
//   mockTranslationSuggestionResponse,
//   mockModuleGetsList,
//   mockLanguageDeleteResponse,
// } from "../__mocks__/data.mock";
//
// // ─── URL Patterns ─────────────────────────────────────────────────────────────
//
// const KEY_GETS_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.GETS);
// const KEY_GET_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.GET);
// const KEY_SAVE_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.SAVE);
// const KEY_DELETE_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.DELETE);
// const KEY_GENERATE_UILM_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.GENERATE_UILM_FILE);
// const KEY_TRANSLATE_ALL_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.TRANSLATE_ALL);
// const KEY_TRANSLATE_KEY_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.TRANSLATE_KEY);
// const KEY_UILM_IMPORT_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.UILM_IMPORT);
// const KEY_UILM_EXPORT_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.UILM_EXPORT);
// const KEY_TIMELINE_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.GET_TIMELINE);
// const KEY_EXPORT_HISTORY_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.GET_EXPORT_HISTORY);
// const KEY_ROLLBACK_PATTERN = new RegExp(LANGUAGE_KEY_ENDPOINTS.ROLLBACK);
//
// const MODULE_GETS_PATTERN = new RegExp(LANGUAGE_MODULE_ENDPOINTS.GETS);
// const MODULE_SAVE_PATTERN = new RegExp(LANGUAGE_MODULE_ENDPOINTS.SAVE);
//
// const LANGUAGE_GETS_PATTERN = new RegExp(LANGUAGE_ENDPOINTS.GETS);
// const LANGUAGE_SAVE_PATTERN = new RegExp(LANGUAGE_ENDPOINTS.SAVE);
// const LANGUAGE_DELETE_PATTERN = new RegExp(LANGUAGE_ENDPOINTS.DELETE);
// const LANGUAGE_SET_DEFAULT_PATTERN = new RegExp(LANGUAGE_ENDPOINTS.SET_DEFAULT);
//
// const ASSISTANT_TRANSLATION_PATTERN = new RegExp(
//   LANGUAGE_ASSISTANT_ENDPOINTS.GET_TRANSLATION_SUGGESTION,
// );
//
// // ─── Default Handlers ─────────────────────────────────────────────────────────
//
// export const localizationHandlers = [
//   // Keys
//   http.post(KEY_GETS_PATTERN, () => HttpResponse.json(mockLanguageKeysResponse)),
//   http.get(KEY_GET_PATTERN, () => HttpResponse.json(mockBlocksLanguageKey)),
//   http.post(KEY_SAVE_PATTERN, () => HttpResponse.json(mockSuccessResponse)),
//   http.delete(KEY_DELETE_PATTERN, () => HttpResponse.json(mockDeleteSuccessResponse)),
//   http.post(KEY_GENERATE_UILM_PATTERN, () => HttpResponse.json(mockDeleteSuccessResponse)),
//   http.post(KEY_TRANSLATE_ALL_PATTERN, () => HttpResponse.json(mockDeleteSuccessResponse)),
//   http.post(KEY_TRANSLATE_KEY_PATTERN, () => HttpResponse.json(mockDeleteSuccessResponse)),
//   http.post(KEY_UILM_IMPORT_PATTERN, () => HttpResponse.json(mockSuccessResponse)),
//   http.post(KEY_UILM_EXPORT_PATTERN, () => HttpResponse.json(mockSuccessResponse)),
//   http.get(KEY_TIMELINE_PATTERN, () => HttpResponse.json(mockGetTimelineResponse)),
//   http.get(KEY_EXPORT_HISTORY_PATTERN, () => HttpResponse.json(mockGetExportHistory)),
//   http.post(KEY_ROLLBACK_PATTERN, () => HttpResponse.json(mockRollbackResponse)),
//
//   // Modules
//   http.get(MODULE_GETS_PATTERN, () => HttpResponse.json(mockModuleGetsList)),
//   http.post(MODULE_SAVE_PATTERN, () => HttpResponse.json(mockSuccessResponse)),
//
//   // Languages
//   http.get(LANGUAGE_GETS_PATTERN, () => HttpResponse.json(mockLanguageConfigList)),
//   http.post(LANGUAGE_SAVE_PATTERN, () => HttpResponse.json(mockSuccessResponse)),
//   http.delete(LANGUAGE_DELETE_PATTERN, () => HttpResponse.json(mockLanguageDeleteResponse)),
//   http.post(LANGUAGE_SET_DEFAULT_PATTERN, () => HttpResponse.json(mockDeleteSuccessResponse)),
//
//   // Assistant
//   http.post(ASSISTANT_TRANSLATION_PATTERN, () =>
//     HttpResponse.json(mockTranslationSuggestionResponse),
//   ),
// ];
//
// // ─── Per-test Handler Factories ───────────────────────────────────────────────
// // Use with server.use(getLanguageKeysHandler(customResponse)) to override default responses in specific test scenarios.
//
// export const getLanguageKeysHandler = (response: JsonBodyType = mockLanguageKeysResponse) =>
//   http.post(KEY_GETS_PATTERN, () => HttpResponse.json(response));
//
// export const getLanguageKeyByIdHandler = (response: JsonBodyType = mockBlocksLanguageKey) =>
//   http.get(KEY_GET_PATTERN, () => HttpResponse.json(response));
//
// export const saveLanguageKeyHandler = (response: JsonBodyType = mockSuccessResponse) =>
//   http.post(KEY_SAVE_PATTERN, () => HttpResponse.json(response));
//
// export const deleteLanguageKeyHandler = (response: JsonBodyType = mockDeleteSuccessResponse) =>
//   http.delete(KEY_DELETE_PATTERN, () => HttpResponse.json(response));
//
// export const getLanguageModulesHandler = (response: JsonBodyType = mockModuleGetsList) =>
//   http.get(MODULE_GETS_PATTERN, () => HttpResponse.json(response));
//
// export const saveLanguageModuleHandler = (response: JsonBodyType = mockSuccessResponse) =>
//   http.post(MODULE_SAVE_PATTERN, () => HttpResponse.json(response));
//
// export const getLanguagesHandler = (response: JsonBodyType = mockLanguageConfigList) =>
//   http.get(LANGUAGE_GETS_PATTERN, () => HttpResponse.json(response));
//
// export const saveLanguageHandler = (response: JsonBodyType = mockSuccessResponse) =>
//   http.post(LANGUAGE_SAVE_PATTERN, () => HttpResponse.json(response));
//
// export const deleteLanguageHandler = (response: JsonBodyType = mockLanguageDeleteResponse) =>
//   http.delete(LANGUAGE_DELETE_PATTERN, () => HttpResponse.json(response));
//
// export const setDefaultLanguageHandler = (response: JsonBodyType = mockDeleteSuccessResponse) =>
//   http.post(LANGUAGE_SET_DEFAULT_PATTERN, () => HttpResponse.json(response));
//
// export const getTimelineHandler = (response: JsonBodyType = mockGetTimelineResponse) =>
//   http.get(KEY_TIMELINE_PATTERN, () => HttpResponse.json(response));
//
// export const getExportHistoryHandler = (response: JsonBodyType = mockGetExportHistory) =>
//   http.get(KEY_EXPORT_HISTORY_PATTERN, () => HttpResponse.json(response));
//
// export const revertKeyTimelineHandler = (response: JsonBodyType = mockRollbackResponse) =>
//   http.post(KEY_ROLLBACK_PATTERN, () => HttpResponse.json(response));
//
// export const importLanguageFileHandler = (response: JsonBodyType = mockSuccessResponse) =>
//   http.post(KEY_UILM_IMPORT_PATTERN, () => HttpResponse.json(response));
//
// export const getTranslationSuggestionHandler = (
//   response: JsonBodyType = mockTranslationSuggestionResponse,
// ) => http.post(ASSISTANT_TRANSLATION_PATTERN, () => HttpResponse.json(response));
//
// // ─── Error Handler Factories ──────────────────────────────────────────────────
//
// export const getLanguageKeysErrorHandler = (status = 500) =>
//   http.post(KEY_GETS_PATTERN, () =>
//     HttpResponse.json({ message: "Internal server error" }, { status }),
//   );
//
// export const getLanguagesErrorHandler = (status = 500) =>
//   http.get(LANGUAGE_GETS_PATTERN, () =>
//     HttpResponse.json({ message: "Internal server error" }, { status }),
//   );
//
// export const saveLanguageKeyErrorHandler = (status = 400) =>
//   http.post(KEY_SAVE_PATTERN, () => HttpResponse.json({ message: "Bad request" }, { status }));
