import { tStatic } from "@seliseblocks/genesis-os/i18n";

/** UILM export SSE payload shape (self-contained for Vite client). */
export interface IUilmExportNotificationMessage {
  denormalizedPayload: string | { Message?: string; FileId?: string; fileId?: string };
}

export type LanguageKeys = { en?: string; de?: string; fr?: string };

export type ILanguage = {
  id: string;
  key: string;
  module: string;
  pages?: string[];
  translation?: LanguageKeys;
  lastModified: string;
  createdOn: string;
};

export interface IBlocksLanguageKey {
  itemId: string;
  keyName: string;
  moduleId: string;
  routes?: string[];
  glossaryIds?: string[];
  resources: IResource[];
  isPartiallyTranslated: boolean;
  lastUpdateDate: string;
  createDate: string;
  context: string;
  /** Rule violations the server stored for this key (per culture); recomputed on save. */
  glossaryViolations?: IKeyGlossaryViolation[];
}

export interface IResource {
  value: string;
  culture: string;
}

/** Key/Gets response. `totalCount` is null only when the request set `includeTotalCount: false`. */
export interface IBlocksLanguageKeyResponse {
  totalCount: number | null;
  keys: IBlocksLanguageKey[];
  /** Keyset token for the rows after this page; null on the last page. */
  nextCursor?: string | null;
  hasMore?: boolean;
  /** True when the duplicates filter was on and the duplicate rows exceeded the server's cap. */
  duplicatesTruncated?: boolean;
}

export interface ISaveBlocksLanguageKeyPayload {
  itemId: string;
  keyName: string;
  moduleId: string;
  resources: IResource[];
  routes: string[];
  glossaryIds?: string[];
  isPartiallyTranslated: boolean;
  isNewKey?: boolean;
  context?: string;
  /** An existing key keeps its stored resources, routes and context; only glossaryIds is saved. */
  glossaryIdsOnly?: boolean;
}

/** Duplicate keys (same module and key name) and duplicate module names for the tenant. */
export interface IDuplicateSummary {
  keyGroupCount: number;
  duplicateKeyRowCount: number;
  extraKeyCount: number;
  moduleGroupCount: number;
  extraModuleCount: number;
  keyUniquenessEnforced: boolean;
  moduleUniquenessEnforced: boolean;
}

export interface IEnforceUniquenessResult {
  keyUniquenessEnforced: boolean;
  moduleUniquenessEnforced: boolean;
  keyGroupCount: number;
  moduleGroupCount: number;
}

export interface IValidationError {
  propertyName: string;
  errorMessage: string;
  attemptedValue: string;
  customState: string;
  severity: number;
  errorCode: string;
  formattedMessagePlaceholderValues: Record<string, string>;
}

export interface ILanguageModule {
  moduleName: string;
  itemId: string;
  description?: string | null;
}

/** The server stores at most this many characters after trimming (SPEC16). */
export const MODULE_DESCRIPTION_MAX_LENGTH = 500;

export type ILanguageConfig = {
  itemId: string;
  languageName: string;
  languageCode: string;
  isDefault?: boolean;
};

export interface IWebhookSecret {
  secret: string;
  headerKey: string;
}

export interface IWebhookConfig {
  itemId?: string;
  projectKey?: string;
  url: string;
  contentType: string;
  blocksWebhookSecret: IWebhookSecret;
  isDisabled: boolean;
}

export type TimelineEvents = {
  id: string;
  date: string;
  time: string;
  description: string;
  currentData?: IBlocksLanguageKey[];
  previousData?: IBlocksLanguageKey[];
  logFrom?: string;
};

export const modules = [
  {
    value: "UILM Tool",
    label: "UILM Tool",
  },
  {
    value: "Commission",
    label: "Commission",
  },
  {
    value: "Performance",
    label: "Performance",
  },
  {
    value: "Resource Centre",
    label: "Resource Centre",
  },
];

export const translation = [
  {
    value: "No_translation",
    label: "No translation",
  },
  {
    value: "Complete",
    label: "Complete",
  },
];

export interface IImportFile {
  messageCoRelationId: string;
  fileId: string;
  /** Still sent for older servers; the server reads the tenant from the session. */
  projectKey?: string;
  /** The review this import applies (SPEC20 §6.6). Absent on the direct path. */
  reviewId?: string;
  contentHash?: string;
  reviewFingerprint?: string;
}

export type LanguageImportKeyStatus = "new" | "changed" | "unchanged" | "blocked";
export type LanguageImportBlockedReason = "emptyKeyName" | "missingModule";
export type LanguageImportWarningCode =
  "unknownLanguages" | "duplicateKeysInFile" | "moduleIdNotFound";

export interface ILanguageImportReviewSummary {
  totalKeys: number;
  newKeys: number;
  changedKeys: number;
  unchangedKeys: number;
  blockedKeys: number;
  newModules: number;
}

export interface ILanguageImportReviewModule {
  moduleName: string;
  moduleId: string | null;
  isNew: boolean;
  newKeys: number;
  changedKeys: number;
  unchangedKeys: number;
  blockedKeys: number;
}

export interface ILanguageImportReviewWarning {
  code: LanguageImportWarningCode;
  count: number;
  samples?: string[];
}

/** The formats a review reads; `xlf` is set on an XLF review in every status (spec #416 §6.2). */
export type LanguageImportFormat = "json" | "csv" | "xlsx" | "xlf";

/**
 * `POST /Key/UilmImportPreview`. For an `.xlf` also the file's language and one of an existing module id
 * and a new module name (spec #416 §6.1); other files send the file id only (C16).
 */
export interface ILanguageImportPreviewRequest {
  fileId: string;
  xlfLanguage?: string;
  xlfModuleId?: string;
  xlfNewModuleName?: string;
}

/** Where a background review is (#305 §6.2): analysed by the worker, ready to review, or refused. */
export type LanguageImportReviewStatus = "analysing" | "ready" | "failed";

/** A problem line of a refused file, as the review status carries it (#305 §6.3). */
export interface ILanguageImportReviewProblem {
  row: number | null;
  message: string;
}

/**
 * A `ready` review: the review screen's fields (SPEC20 §6.2), read from `POST /Key/UilmImportReview` or
 * `POST /Key/UilmImportOpenReview` (#305 §6.3).
 */
export interface ILanguageImportReview {
  isSuccess: boolean;
  reviewId: string;
  /** Missing on a review answered before #305: read as `ready`. */
  status?: LanguageImportReviewStatus;
  fileId?: string;
  createdAt?: string;
  expiresAt: string;
  fileName: string;
  format: LanguageImportFormat;
  /** An XLF review's settings (spec #416 §6.2), in every status. */
  xlfLanguage?: string | null;
  xlfModuleId?: string | null;
  xlfNewModuleName?: string | null;
  contentHash: string;
  reviewFingerprint: string;
  summary: ILanguageImportReviewSummary;
  modules: ILanguageImportReviewModule[];
  languages: { imported: string[]; unknown: string[] };
  warnings: ILanguageImportReviewWarning[];
  /** Set when `failed` (#305 §6.3). */
  errorCode?: string | null;
  problems?: ILanguageImportReviewProblem[] | null;
  errors?: Record<string, string> | null;
}

/**
 * A review in any status (#305 §6.3): the answer of `UilmImportPreview` (`analysing`), and of
 * `UilmImportReview` / `UilmImportOpenReview`. The review screen's fields are there only when `ready`;
 * `errorCode` and `problems` only when `failed`.
 */
export type ILanguageImportReviewState = Partial<ILanguageImportReview> & {
  isSuccess: boolean;
  reviewId: string;
  status: LanguageImportReviewStatus;
  fileId: string;
  fileName: string;
};

export interface ILanguageImportReviewChange {
  culture: string;
  current: string | null;
  incoming: string | null;
}

/** One row of `POST /Key/UilmImportReviewKeys` (SPEC20 §6.3). */
export interface ILanguageImportReviewKey {
  rowIndex: number;
  moduleName: string;
  keyName: string;
  status: LanguageImportKeyStatus;
  reasonCode: LanguageImportBlockedReason | null;
  changes: ILanguageImportReviewChange[];
}

export interface ILanguageImportReviewKeysRequest {
  reviewId: string;
  /** 1-based. */
  page: number;
  pageSize: number;
  status: LanguageImportKeyStatus | null;
  moduleName: string | null;
  search: string | null;
}

export interface ILanguageImportReviewKeysResponse {
  isSuccess: boolean;
  totalCount: number;
  page: number;
  pageSize: number;
  keys: ILanguageImportReviewKey[];
}

/** `Result` of the import notification (SPEC20 §6.7). */
export interface ILanguageImportResult {
  created: number;
  updated: number;
  unchanged: number;
  skipped: number;
  newModules: number;
  skippedLanguages: string[];
  errorCode: string | null;
}

export interface ILanguageImportRequest {
  correlationId: string;
  fileName: string;
}

export interface IModuleGets {
  moduleName: string;
  name: string | null;
  itemId: string;
  createDate: string;
  lastUpdateDate: string;
  createdBy: string | null;
  lastUpdatedBy: string | null;
  tenantId: string;
  description?: string | null;
}

export interface IDeleteModuleRequest {
  itemId: string;
  targetModuleId?: string;
  deleteKeys?: boolean;
}

export interface ITagGlossaryRequest {
  moduleId: string;
  glossaryIds: string[];
  projectKey?: string;
}

/** The formats the console exports (SPEC24 §6.1): JSON, XLSX, CSV and XLF (spec #416 §4). */
export type ExportOutputType = 0 | 3 | 4 | 5;

/** POST Key/UilmExport. `appIds` is omitted for all modules; `languages: []` means all languages. */
export interface IKeyUilmExport {
  outputType: ExportOutputType;
  messageCoRelationId: string;
  appIds?: string[];
  languages: string[];
  startDate?: string;
  endDate?: string;
}

/** The answer to Key/UilmExport: the queued file's id and name. */
export interface IUilmExportResponse {
  isSuccess: boolean;
  fileId?: string;
  fileName?: string;
  errors?: Record<string, string> | null;
}

/** One AI model a project may use for translations (`GET /Assistant/Models`). */
export interface IAiModel {
  id: string;
  name: string;
  isDefault: boolean;
}

/** The project's AI model setting (`GET /Assistant/Settings`); a null `modelId` means the default model. */
export interface IAiSettings {
  modelId: string | null;
  isAllowed: boolean;
  defaultModelId: string | null;
  updatedBy: string | null;
  updatedDate: string | null;
}

export interface IBaseMutationResponse {
  errors: null | unknown;
  isSuccess: boolean;
}

/** The Key/Gets filter without its paging fields: the keys a list shows, or a bulk action acts on. */
export interface IKeyListFilter {
  searchKey: string;
  moduleIds: string[];
  isPartiallyTranslated: boolean;
  sortProperty: string;
  isDescending: boolean;
  createDateRange?: { startDate?: string; endDate?: string };
  lastUpdateDateRange?: { startDate?: string; endDate?: string };
  resourceSearchFilters?: { culture: string; searchText: string }[];
  missingLanguages?: string[];
  onlyDuplicates?: boolean;
  hasGlossaryViolations?: boolean;
}

/** A bulk Delete or Translate response; `matchedCount` is how many keys the server acted on. */
export interface IBulkKeyActionResponse extends IBaseMutationResponse {
  matchedCount?: number | null;
}

/**
 * Bulk delete by key IDs, or by filter: the server resolves the matching keys minus the excluded
 * ones and refuses when they no longer number `expectedCount`.
 */
export type IDeleteKeysPayload =
  | { itemIds: string[] }
  | { filter: IKeyListFilter; excludedItemIds: string[]; expectedCount: number };

interface ITranslateKeysOptions {
  defaultLanguage: string;
  messageCoRelationId?: string;
  ProjectKey?: string;
}

/** Bulk translate by key IDs, or by filter (same rules as {@link IDeleteKeysPayload}). */
export type ITranslateKeysPayload = ITranslateKeysOptions &
  (
    | { keyIds: string[] }
    | { filter: IKeyListFilter; excludedKeyIds: string[]; expectedCount: number }
  );

export interface IGetTimelineResponse {
  totalCount: number;
  timelines: Array<{
    itemId: string;
    logFrom: string;
    userName: string;
    createDate: string;
    userId: string;
    previousData?: IBlocksLanguageKey[];
    currentData?: IBlocksLanguageKey[];
  }>;
}

export type ExportStatus = "InProgress" | "Ready" | "Failed";

/** One export record (SPEC23 §6.2). Rows from before the status existed have only the first four fields and Ready. */
export interface IExportFileDetails {
  fileId: string;
  fileName: string;
  createDate: string;
  createdBy: string;
  status?: ExportStatus;
  outputType?: "Json" | "Xlsx" | "Csv" | "Xlf" | null;
  moduleIds?: string[] | null;
  languages?: string[] | null;
  ignoredLanguages?: string[] | null;
  startDate?: string | null;
  endDate?: string | null;
  keyCount?: number | null;
  sizeBytes?: number | null;
  completedAt?: string | null;
  errorCode?: string | null;
  errorMessage?: string | null;
}

export interface IGetExportHistory {
  totalCount: number;
  uilmExportedFiles: Array<IExportFileDetails>;
}

export type ExportHistoryFilters = {
  searchText?: string;
  startDate?: string;
  endDate?: string;
};

export interface IRollbackResponse {
  errors: null | string;
  isSuccess: boolean;
}

export interface IUilmExportNotificationData {
  message: IUilmExportNotificationMessage;
  FileId: string;
}

export interface ILocalizationTimelineEntry {
  operationId: string;
  logFrom: string;
  userName: string;
  userId: string;
  createDate: string;
  affectedKeysCount: number;
  currentData?: IBlocksLanguageKey;
  previousData?: IBlocksLanguageKey;
}

export interface IGetLocalizationTimelineResponse {
  totalCount: number;
  operations: ILocalizationTimelineEntry[];
}

export interface IGetTimelineByOperationIdResponse {
  totalCount: number;
  timelines: Array<{
    itemId: string;
    operationId: string;
    logFrom: string;
    userName: string;
    createDate: string;
    userId: string;
    previousData?: IBlocksLanguageKey;
    currentData?: IBlocksLanguageKey;
  }>;
}

// Glossary types

export type GlossaryType =
  "Full form" | "Acronym" | "Abbreviation" | "Short form" | "Phrase" | "Variant";

// The label is read through a getter so it is translated when it is shown, not at import time.
const glossaryTypeOption = (
  value: GlossaryType,
  labelKey: string,
): { value: GlossaryType; label: string } => ({
  value,
  get label() {
    return tStatic("localization.shared", labelKey);
  },
});

export const GLOSSARY_TYPE_OPTIONS: { value: GlossaryType; label: string }[] = [
  glossaryTypeOption("Full form", "GLOSSARY_TYPE.FULL_FORM"),
  glossaryTypeOption("Acronym", "GLOSSARY_TYPE.ACRONYM"),
  glossaryTypeOption("Abbreviation", "GLOSSARY_TYPE.ABBREVIATION"),
  glossaryTypeOption("Short form", "GLOSSARY_TYPE.SHORT_FORM"),
  glossaryTypeOption("Phrase", "GLOSSARY_TYPE.PHRASE"),
  glossaryTypeOption("Variant", "GLOSSARY_TYPE.VARIANT"),
];

export interface IGlossary {
  itemId: string;
  name: string;
  language?: string;
  type?: string;
  context?: string;
  additionalNote?: string;
  isGlobal?: boolean;
  moduleIds?: string[];
  createDate: string;
  lastUpdateDate: string;
  /** Optimistic-concurrency version (0 for terms saved before versioning). */
  version?: number;
  /** Structured terminology, resolved by the server (also for terms not yet migrated). */
  rule?: GlossaryRuleDto;
  caseSensitive?: boolean;
  variants?: string[];
  translations?: IGlossaryTranslation[];
  status?: GlossaryStatus;
  /** 0 = legacy (terminology in `additionalNote`), 2 = structured fields stored. */
  schemaVersion?: number;
  /** Merge-on-omit like the structured fields: a save without them keeps the stored values. */
  partOfSpeech?: GlossaryPartOfSpeech | null;
  usageExamples?: string[] | null;
}

export type GlossaryPartOfSpeech = "noun" | "verb" | "adjective" | "adverb" | "phrase" | "other";

export const GLOSSARY_PARTS_OF_SPEECH: readonly GlossaryPartOfSpeech[] = [
  "noun",
  "verb",
  "adjective",
  "adverb",
  "phrase",
  "other",
];

// Getters, so each label is translated when it is shown, not at import time.
export const GLOSSARY_PART_OF_SPEECH_LABELS: Record<GlossaryPartOfSpeech, string> = {
  get noun() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.NOUN");
  },
  get verb() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.VERB");
  },
  get adjective() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.ADJECTIVE");
  },
  get adverb() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.ADVERB");
  },
  get phrase() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.PHRASE");
  },
  get other() {
    return tStatic("localization.shared", "GLOSSARY_PART_OF_SPEECH.OTHER");
  },
};

export type GlossaryRuleDto = "translate" | "keep" | "forbidden";

export type GlossaryStatus = "draft" | "approved" | "deprecated";

export const GLOSSARY_STATUSES: readonly GlossaryStatus[] = ["draft", "approved", "deprecated"];

export interface IGlossaryTranslation {
  language: string;
  value: string;
  forbiddenValues: string[];
}

export type GlossaryViolationKindDto = "missing-translation" | "missing-keep" | "forbidden-used";

/** A violation stored on a key by the server (Translate All or Key/Save recompute). */
export interface IKeyGlossaryViolation {
  culture: string;
  glossaryId: string;
  term: string;
  kind: GlossaryViolationKindDto;
  expected?: string;
  found?: string;
  detectedAt: string;
}

/** A term the server's prompt applied to a suggestion; `expected` only under Translate. */
export interface IAppliedTerm {
  glossaryId: string;
  term: string;
  rule: GlossaryRuleDto;
  expected?: string;
}

/** A matched Translate glossary with no approved translation for the requested target. */
export interface IMissingGlossaryTranslation {
  glossaryId: string;
  term: string;
}

/** A violation in a suggestion response (no culture: it is the requested target). */
export interface IGlossaryViolationDto {
  glossaryId: string;
  term: string;
  kind: GlossaryViolationKindDto;
  expected?: string;
  found?: string;
}

export interface IGlossaryFilters {
  rule?: GlossaryRuleDto;
  status?: GlossaryStatus;
  /** Culture code: Translate terms without a translation for it. */
  missingTranslation?: string;
  /** Culture code of the term's own language. */
  language?: string;
  /** Exact type, case-insensitive. */
  type?: string;
  scope?: GlossaryScopeFilter;
  sortBy?: GlossarySortBy;
  /** Server default: true for dates, false for name. */
  sortDescending?: boolean;
}

/** `project` = whole project; `modules` = tagged to specific modules. */
export type GlossaryScopeFilter = "project" | "modules";

export type GlossarySortBy = "name" | "createDate" | "lastUpdateDate";

export interface IGetGlossariesByIdsResponse {
  items: IGlossary[];
}

export interface IGlossaryUsageResponse {
  keyCount: number;
  keys: { itemId: string; keyName: string; moduleId: string }[];
  moduleIds: string[];
  violationKeyCount: number;
  /** Keys the glossary applies to (its scope), not only those tagged with it. */
  affectedKeyCount?: number;
  isGlobal?: boolean;
}

export type GlossaryMatchScope = "key" | "module" | "global" | "other";

/** One `/Glossary/Match` hit; `start`/`length` are UTF-16 offsets into the request text. */
export interface IGlossaryMatchDto {
  glossaryId: string;
  start: number;
  length: number;
  surface: string;
  term: string;
  rule: GlossaryRuleDto;
  status: GlossaryStatus;
  caseSensitive: boolean;
  variants?: string[];
  scope: GlossaryMatchScope;
  definition: string;
  /** Only the values active under the term's rule. */
  translations: IGlossaryTranslation[];
  partOfSpeech?: GlossaryPartOfSpeech | null;
  usageExamples?: string[] | null;
}

export interface IMatchGlossaryRequest {
  text: string;
  language: string;
  moduleId?: string;
  keyId?: string;
  glossaryIds?: string[];
  mode?: "applicable" | "all";
}

export interface IMatchGlossaryResponse {
  matches: IGlossaryMatchDto[];
}

export interface ITranslationSuggestionResponse {
  content: string;
  appliedTerms?: IAppliedTerm[];
  glossaryViolations?: IGlossaryViolationDto[];
  missingGlossaryTranslations?: IMissingGlossaryTranslation[];
  errors: unknown;
  isSuccess: boolean;
}

export interface IGetGlossariesResponse {
  items: IGlossary[];
  totalCount: number;
}

export interface IGetSuggestedGlossariesResponse {
  suggestedGlossaries: IGlossary[];
}
