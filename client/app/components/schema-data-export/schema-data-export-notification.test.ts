import { describe, expect, it } from "vitest";
import { readSchemaDataExportNotification } from "@/components/schema-data-export/schema-data-export-notification";

const payload = {
  IsSuccess: true,
  FileId: "f1",
  Kind: "schema-data-export",
  ProjectKey: "p1",
  SchemaName: "Order",
};
const event = (denormalizedPayload: unknown) => ({ message: { denormalizedPayload } });

describe("readSchemaDataExportNotification", () => {
  it("reads the payload as JSON text", () => {
    expect(readSchemaDataExportNotification(event(JSON.stringify(payload)))).toEqual({
      fileId: "f1",
      isSuccess: true,
    });
  });

  it("reads an object payload, wrapped in Message or flat", () => {
    expect(readSchemaDataExportNotification(event({ Message: payload }))).toEqual({
      fileId: "f1",
      isSuccess: true,
    });
    expect(readSchemaDataExportNotification(event(JSON.stringify({ Message: payload })))).toEqual({
      fileId: "f1",
      isSuccess: true,
    });
    expect(readSchemaDataExportNotification(event({ ...payload, IsSuccess: false }))).toEqual({
      fileId: "f1",
      isSuccess: false,
    });
  });

  it("reads camelCase fields too", () => {
    expect(
      readSchemaDataExportNotification(
        event({ isSuccess: true, fileId: "f2", kind: "schema-data-export" }),
      ),
    ).toEqual({ fileId: "f2", isSuccess: true });
  });

  it("ignores a schema export notification, which has no Kind (C7)", () => {
    expect(readSchemaDataExportNotification(event({ IsSuccess: true, FileId: "f1" }))).toBeNull();
    expect(readSchemaDataExportNotification(event({ ...payload, Kind: "other" }))).toBeNull();
  });

  it.each([
    ["not JSON", event("{not json")],
    ["no FileId", event({ ...payload, FileId: undefined })],
    ["an empty FileId", event({ ...payload, FileId: "" })],
    ["a FileId that is not text", event({ ...payload, FileId: 7 })],
    ["no IsSuccess", event({ ...payload, IsSuccess: undefined })],
    ["an IsSuccess that is not a boolean", event({ ...payload, IsSuccess: "true" })],
    ["no denormalizedPayload", { message: {} }],
    ["no message", {}],
    ["an array payload", event([payload])],
    ["null", null],
    ["text", "schema-export"],
  ])("ignores a malformed event (%s) without throwing (C12)", (_label, detail) => {
    expect(() => readSchemaDataExportNotification(detail)).not.toThrow();
    expect(readSchemaDataExportNotification(detail)).toBeNull();
  });
});
