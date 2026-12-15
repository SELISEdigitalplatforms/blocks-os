/** Body of `POST schema-exchange/import-data` (#385 §6.1). */
export interface IDataImportPayload {
  schemaName: string;
  /** The Storage file id of the uploaded import file. */
  fileId: string;
  /** Echoed as `CorrelationId` in the `data-import` notification. */
  messageCoRelationId: string;
}

/** `data` of the endpoint's 200 answer. */
export interface IDataImportResponse {
  isSuccess?: boolean;
  data?: { acknowledged?: boolean; itemId?: string } | null;
}

/** The job-level and validation codes a `data-import` notification can carry. */
export type DataImportErrorCode =
  | "VALIDATION_FAILED"
  | "INVALID_FILE"
  | "FILE_NOT_FOUND"
  | "FILE_TOO_LARGE"
  | "SCHEMA_NOT_LIVE"
  | "ATOMIC_NOT_SUPPORTED"
  | "TRANSACTION_CONFLICT"
  | "TRANSACTION_TIMEOUT"
  | "TRANSACTION_TOO_LARGE"
  | "TRANSACTION_OUTCOME_UNKNOWN"
  | "IMPORT_FAILED";

/** One record error of a failed import, as the notification lists it (PascalCase names). */
export interface IDataImportRecordError {
  /** 1-based record number; null when the error belongs to no single record. */
  Record: number | null;
  Field: string | null;
  Message: string;
  ValidationType: string | null;
}

/** The `data-import` notification payload exactly as #385 sends it (§6.4). */
export interface IDataImportNotificationPayload {
  IsSuccess: boolean;
  SchemaName: string;
  FileId: string;
  CorrelationId: string;
  ImportedCount: number;
  ErrorCode: string | null;
  TotalErrorCount: number;
  Errors: IDataImportRecordError[];
  title?: string;
  description?: string;
}

/** A readable `data-import` result: the payload with every list and count checked. */
export interface DataImportResult {
  isSuccess: boolean;
  correlationId: string;
  fileId: string;
  importedCount: number;
  /** Null on success; an unknown code is kept as sent and worded as IMPORT_FAILED. */
  errorCode: string | null;
  totalErrorCount: number;
  errors: { record: number | null; field: string | null; message: string }[];
}
