import { describe, expect, it } from "vitest";
import { parseDataImportNotification } from "@/modules/data/data-gateway/utils/data-import-notification";
import fixtures from "@/modules/data/data-gateway/utils/data-import-notification.fixtures.json";

const asString = (payload: unknown) => ({
  message: { denormalizedPayload: JSON.stringify(payload) },
});
const asObject = (payload: unknown) => ({ message: { denormalizedPayload: payload } });
const wrapped = (payload: unknown) => ({
  message: { denormalizedPayload: JSON.stringify({ Message: payload }) },
});

describe("parseDataImportNotification", () => {
  it.each([
    ["a JSON string", asString],
    ["an object", asObject],
    ["a JSON string wrapped in Message", wrapped],
  ])("reads #385's success payload sent as %s", (_, shape) => {
    expect(parseDataImportNotification(shape(fixtures.success))).toEqual({
      isSuccess: true,
      correlationId: "c-1",
      fileId: "f-1",
      importedCount: 2,
      skippedCount: 0,
      errorCode: null,
      totalErrorCount: 0,
      errors: [],
    });
  });

  it("reads the skipped count, and none from a server that does not send it", () => {
    const skipped = { ...fixtures.success, SkippedCount: 3 };
    expect(parseDataImportNotification(asString(skipped))?.skippedCount).toBe(3);
    const older = { ...fixtures.success, SkippedCount: undefined };
    expect(parseDataImportNotification(asString(older))?.skippedCount).toBe(0);
  });

  it("reads a validation failure with its record errors and total count", () => {
    expect(parseDataImportNotification(asString(fixtures.validationFailure))).toEqual({
      isSuccess: false,
      correlationId: "c-1",
      fileId: "f-1",
      importedCount: 0,
      skippedCount: 0,
      errorCode: "VALIDATION_FAILED",
      totalErrorCount: 60,
      errors: [
        { record: 1, field: "Name", message: "Field 'Name' is required." },
        { record: 2, field: "Name", message: "Field 'Name' is required." },
        { record: null, field: "Name", message: "Duplicate." },
      ],
    });
  });

  it("reads a job-level failure code with no record errors", () => {
    const result = parseDataImportNotification(asObject(fixtures.jobFailure));
    expect(result).toMatchObject({
      isSuccess: false,
      errorCode: "ATOMIC_NOT_SUPPORTED",
      errors: [],
    });
  });

  it.each([
    ["no notification", undefined],
    ["no message", {}],
    ["no payload", { message: {} }],
    ["an empty payload", { message: { denormalizedPayload: "" } }],
    ["unreadable JSON", { message: { denormalizedPayload: "{not json" } }],
    ["a JSON array", asString([1, 2])],
    ["no correlation id", asObject({ ...fixtures.success, CorrelationId: "" })],
    ["no success flag", asObject({ ...fixtures.success, IsSuccess: "true" })],
  ])("ignores %s (C7)", (_, notification) => {
    expect(parseDataImportNotification(notification)).toBeNull();
  });

  it("reads missing or malformed counts and lists as empty, and never under-counts the listed errors", () => {
    const result = parseDataImportNotification(
      asObject({
        IsSuccess: false,
        CorrelationId: "c-2",
        ImportedCount: "2",
        TotalErrorCount: -1,
        Errors: [{ Record: 0, Field: "", Message: 5 }, "not an error"],
      }),
    );
    expect(result).toEqual({
      isSuccess: false,
      correlationId: "c-2",
      fileId: "",
      importedCount: 0,
      skippedCount: 0,
      errorCode: null,
      totalErrorCount: 1,
      errors: [{ record: null, field: null, message: "" }],
    });
  });
});
