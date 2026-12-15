import { describe, expect, it } from "vitest";
import {
  firstFailureMessage,
  formatRecordError,
  jobFailureKey,
  startRefusalKey,
  startRefusalOf,
  uploadFailureKey,
} from "@/modules/data/data-gateway/components/schema-data/import-data/import-texts";
import type { DataImportResult } from "@/modules/data/data-gateway/models/data-import";

const t = (key: string, values?: Record<string, string | number>) =>
  values ? `${key}(${Object.values(values).join(",")})` : key;
const fmt = (value: number) => `#${value}`;

const failure = (extra: Partial<DataImportResult>): DataImportResult => ({
  isSuccess: false,
  correlationId: "c",
  fileId: "f",
  importedCount: 0,
  errorCode: null,
  totalErrorCount: 0,
  errors: [],
  ...extra,
});

describe("import texts", () => {
  it.each([
    [501, "atomic-not-supported"],
    [404, "not-found"],
    [413, "file-too-large"],
    [403, "not-allowed"],
    [401, "failed"],
    [400, "failed"],
    [500, "failed"],
  ])("reads HTTP %s as %s (§6.5, Q3)", (status, refusal) => {
    expect(startRefusalOf({ status, errors: [] })).toBe(refusal);
  });

  it("reads a failure without a status as failed", () => {
    expect(startRefusalOf(new Error("offline"))).toBe("failed");
    expect(startRefusalOf(null)).toBe("failed");
  });

  it("maps every refusal and upload failure to its key", () => {
    expect(startRefusalKey("atomic-not-supported")).toBe("DATA_IMPORT.ATOMIC_NOT_SUPPORTED");
    expect(startRefusalKey("schema-not-live")).toBe("DATA_IMPORT.START_SCHEMA_NOT_LIVE");
    expect(startRefusalKey("file-not-found")).toBe("DATA_IMPORT.START_FILE_NOT_FOUND");
    expect(startRefusalKey("not-found")).toBe("DATA_IMPORT.START_FILE_NOT_FOUND");
    expect(startRefusalKey("file-too-large")).toBe("DATA_IMPORT.FILE_TOO_LARGE");
    expect(startRefusalKey("not-allowed")).toBe("DATA_IMPORT.START_NOT_ALLOWED");
    expect(startRefusalKey("failed")).toBe("DATA_IMPORT.START_FAILED");
    expect(uploadFailureKey("storage-limit")).toBe("DATA_IMPORT.STORAGE_LIMIT");
    expect(uploadFailureKey("forbidden")).toBe("DATA_IMPORT.UPLOAD_FORBIDDEN");
    expect(uploadFailureKey("refused")).toBe("DATA_IMPORT.UPLOAD_REFUSED");
    expect(uploadFailureKey("upload-failed")).toBe("DATA_IMPORT.UPLOAD_FAILED");
  });

  it.each([
    ["INVALID_FILE", "FAILURE_INVALID_FILE"],
    ["FILE_NOT_FOUND", "FAILURE_FILE_NOT_FOUND"],
    ["FILE_TOO_LARGE", "FAILURE_FILE_TOO_LARGE"],
    ["SCHEMA_NOT_LIVE", "FAILURE_SCHEMA_NOT_LIVE"],
    ["ATOMIC_NOT_SUPPORTED", "ATOMIC_NOT_SUPPORTED"],
    ["TRANSACTION_CONFLICT", "FAILURE_TRANSACTION_CONFLICT"],
    ["TRANSACTION_TIMEOUT", "FAILURE_TRANSACTION_TIMEOUT"],
    ["TRANSACTION_TOO_LARGE", "FAILURE_TRANSACTION_TOO_LARGE"],
    ["TRANSACTION_OUTCOME_UNKNOWN", "FAILURE_TRANSACTION_OUTCOME_UNKNOWN"],
    ["IMPORT_FAILED", "FAILURE_IMPORT_FAILED"],
    ["SOMETHING_NEW", "FAILURE_IMPORT_FAILED"],
    [null, "FAILURE_IMPORT_FAILED"],
  ])("words job-level code %s with %s (H10)", (code, key) => {
    expect(jobFailureKey(code)).toBe(`DATA_IMPORT.${key}`);
  });

  it("formats a record error, leaving out the null record and field parts", () => {
    expect(formatRecordError({ record: 2, field: "Price", message: "Bad." }, t, fmt)).toBe(
      "DATA_IMPORT.RECORD_NUMBER(#2) · Price · Bad.",
    );
    expect(formatRecordError({ record: null, field: "Name", message: "Duplicate." }, t, fmt)).toBe(
      "Name · Duplicate.",
    );
    expect(formatRecordError({ record: 3, field: null, message: "Not an object." }, t, fmt)).toBe(
      "DATA_IMPORT.RECORD_NUMBER(#3) · Not an object.",
    );
  });

  it("uses the first record error for a validation failure and the code's text otherwise", () => {
    const validation = failure({
      errorCode: "VALIDATION_FAILED",
      totalErrorCount: 2,
      errors: [
        { record: 1, field: "Name", message: "Required." },
        { record: 2, field: "Name", message: "Required." },
      ],
    });
    expect(firstFailureMessage(validation, t, fmt)).toBe(
      "DATA_IMPORT.RECORD_NUMBER(#1) · Name · Required.",
    );
    expect(firstFailureMessage(failure({ errorCode: "TRANSACTION_TIMEOUT" }), t, fmt)).toBe(
      "DATA_IMPORT.FAILURE_TRANSACTION_TIMEOUT",
    );
    expect(firstFailureMessage(failure({ errorCode: "VALIDATION_FAILED" }), t, fmt)).toBe(
      "DATA_IMPORT.FAILURE_IMPORT_FAILED",
    );
  });
});
