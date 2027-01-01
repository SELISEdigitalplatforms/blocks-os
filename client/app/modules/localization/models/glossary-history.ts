/** Glossary history (SPEC40 `GET Glossary/History` and `POST Glossary/Restore`, shown by SPEC41). */

export type GlossaryHistoryAction =
  "created" | "updated" | "restored" | "deleted" | "moduleAdded" | "moduleRemoved";

export const GLOSSARY_HISTORY_ACTIONS: readonly GlossaryHistoryAction[] = [
  "created",
  "updated",
  "restored",
  "deleted",
  "moduleAdded",
  "moduleRemoved",
];

export type GlossaryHistorySource =
  "save" | "import" | "restore" | "delete" | "moduleTagging" | "moduleDeleted";

/** One changed field: values are string arrays ([] when empty, booleans "true" / "false"). */
export interface IGlossaryFieldChange {
  field: string;
  before: string[];
  after: string[];
}

export interface IGlossaryHistoryEntry {
  itemId: string;
  glossaryId: string;
  glossaryName: string;
  action: GlossaryHistoryAction;
  source: GlossaryHistorySource;
  operationId: string;
  userId: string | null;
  userName: string;
  createDate: string;
  versionBefore: number | null;
  versionAfter: number | null;
  moduleId: string | null;
  restoredFromId: string | null;
  affectedKeyCount: number | null;
  isRestorable: boolean;
  changes: IGlossaryFieldChange[];
}

export interface IGlossaryApproval {
  userId: string | null;
  userName: string;
  date: string;
  historyItemId: string;
}

export interface IGlossaryHistoryResponse {
  totalCount: number;
  items: IGlossaryHistoryEntry[];
  lastApproval: IGlossaryApproval | null;
}

export type GlossaryHistoryPageSize = 20 | 50;

export const GLOSSARY_HISTORY_PAGE_SIZES: GlossaryHistoryPageSize[] = [20, 50];

export interface GlossaryHistoryParams {
  glossaryId?: string;
  actions?: GlossaryHistoryAction[];
  userId?: string;
  statusChangesOnly?: boolean;
  /** ISO date. */
  from?: string;
  /** ISO date. */
  to?: string;
  /** Zero-based. */
  pageNumber: number;
  pageSize: GlossaryHistoryPageSize;
}

/** `POST Glossary/Restore` answers 200 with this; a refusal is a 400 or 404 (thrown as an `HttpError`). */
export interface IApiResponse {
  success: boolean;
  errorMessage: string | null;
  validationErrors: { propertyName: string; errorMessage: string }[] | null;
}

export interface IRestoreGlossaryVersionRequest {
  historyItemId: string;
  version: number;
}
