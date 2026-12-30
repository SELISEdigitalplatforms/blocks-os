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

/** A readable `data-import` result: the payload with every list and count checked. */
export interface DataImportResult {
  isSuccess: boolean;
  correlationId: string;
  fileId: string;
  importedCount: number;
  /** Records of an export file left alone because they already exist. */
  skippedCount: number;
  /** Null on success; an unknown code is kept as sent and worded as IMPORT_FAILED. */
  errorCode: string | null;
  totalErrorCount: number;
  errors: { record: number | null; field: string | null; message: string }[];
}
