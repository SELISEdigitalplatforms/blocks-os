/** One schema picked on the import review, with the fingerprint the latest preview showed for it. */
export interface IImportSchemaItem {
  schemaName: string;
  /** The row's `currentFingerprint`; null for a schema that does not exist yet. */
  expectedFingerprint: string | null;
}

/** Schema import REST payload after file upload / correlation (UILM-aligned shape). */
export interface IImportFile {
  messageCoRelationId: string;
  fileId: string;
  projectKey: string;
  /** The previewed file's content hash; null for a legacy file. */
  contentHash: string | null;
  /** The ticked rows of the latest preview. Never empty: the dialog's Import button is disabled at 0. */
  items: IImportSchemaItem[];
}

/** Body of `POST schema-exchange/export-data` (#345 §6.1): the schema and a correlation id, nothing else. */
export interface ISchemaDataExportPayload {
  schemaName: string;
  messageCoRelationId: string;
}

/** Body of `POST schema-exchange/import/preview`. */
export interface ISchemaImportPreviewRequest {
  fileId: string;
}

export type SchemaImportRowStatus = "new" | "same" | "changed" | "blocked";

/** Why a row is blocked; any other code shows the generic blocked text. */
export type SchemaImportReasonCode =
  | "invalid"
  | "reservedCollectionName"
  | "collectionNameConflict"
  | "duplicateInFile"
  | "ambiguousMatch"
  | "dependencyBlocked";

/** One difference between the project (`mine`) and the file (`incoming`), keyed by its address in `field`. */
export interface ISchemaImportChange {
  /** e.g. `field:email.isUniqueData`, `policy:rls:p1:READ`, `validation:email:Regex`, `index:email_1`. */
  field: string;
  /** The server's English label; the console builds its own from `field` and uses this only as a fallback. */
  label: string;
  kind: "added" | "removed" | "changed";
  mine: string | null;
  incoming: string | null;
}

/** A unique index the import would add whose data may not allow it. */
export interface ISchemaImportWarning {
  index: string;
  code: "duplicates" | "couldNotCheck";
}

export interface ISchemaImportPreviewRow {
  schemaName: string;
  status: SchemaImportRowStatus;
  reasonCode: SchemaImportReasonCode | string | null;
  /** Validator and cross-schema messages behind a blocked row (server English). */
  reasons: string[];
  /** Hash of the schema's current state; null when it does not exist. Sent back on apply. */
  currentFingerprint: string | null;
  /** Other schemas of the file this one needs. */
  requires: string[];
  warnings: ISchemaImportWarning[];
  changes: ISchemaImportChange[];
  /**
   * Compact canonical JSON of the compared state (here now and in the file) of a changed row, for Compare JSON.
   * Null or absent for other rows, for a row over the preview's size caps, and from an older server.
   */
  currentJson?: string | null;
  incomingJson?: string | null;
  /** True only for a changed row whose compare JSON was left out by a size cap. */
  compareJsonOmitted?: boolean;
}

/** The review of an import file: one row per schema of the file, in file order. */
export interface ISchemaImportPreview {
  format: "v2" | "legacy" | string;
  /** Sent back on apply; null for a legacy file. */
  contentHash: string | null;
  options: string[] | null;
  rows: ISchemaImportPreviewRow[];
}

export interface ISchemaImportPreviewResponse {
  isSuccess: boolean;
  message?: string | null;
  httpStatusCode?: number;
  data: ISchemaImportPreview | null;
  errors?: unknown;
}

/**
 * SignalR / notifier envelope for schema export completion (same denormalized shape as UILM export).
 */
export interface ISchemaExportNotificationData {
  message: {
    denormalizedPayload:
      | string
      | {
          Message?: Record<string, unknown>;
        };
  };
}

/** A schema the import job left out: `changedAfterPreview` or `blocked:<reasonCode>`. */
export interface ISchemaImportSkipped {
  SchemaName: string;
  Reason: string;
}

/** An index call of the import job that failed; `Reason` is a schema index error code. */
export interface ISchemaImportFailedIndex {
  SchemaName: string;
  IndexName: string;
  Reason: string;
}

/**
 * Denormalized payload of the `schema-import` notification sent when the Worker finishes an import.
 * `Errors` holds the import validator's messages on a validation failure and is empty otherwise;
 * `CorrelationId` is the import request's correlation id. Older servers send neither, nor the
 * result lists (`Created` … `FailedIndexes`), which a reviewed import fills.
 */
export interface ISchemaImportNotificationPayload {
  IsSuccess: boolean;
  FileId?: string;
  ImportedSchemaCount?: number;
  Errors?: string[];
  CorrelationId?: string;
  Created?: string[];
  Updated?: string[];
  Unchanged?: string[];
  Skipped?: ISchemaImportSkipped[];
  FailedIndexes?: ISchemaImportFailedIndex[];
}

/** The result lists of a `schema-import` notification, each empty when the payload lacks it. */
export interface ISchemaImportResultLists {
  created: string[];
  updated: string[];
  unchanged: string[];
  skipped: ISchemaImportSkipped[];
  failedIndexes: ISchemaImportFailedIndex[];
}
