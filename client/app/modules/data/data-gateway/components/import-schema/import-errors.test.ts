import { describe, expect, it } from "vitest";
import { HttpError } from "@/modules/data/lib/http";
import {
  readSchemaImportError,
  schemaImportErrorText,
} from "@/modules/data/data-gateway/components/import-schema/import-errors";

// What the HTTP client throws for a ServiceResponse: `errors` is the body's `errors` array.
const failure = (status: number, entries: { propertyName: string; errorMessage: string }[] = []) =>
  new HttpError(status, { errors: entries as never });

describe("readSchemaImportError", () => {
  it.each([
    [404, "FILE_NOT_FOUND"],
    [413, "FILE_TOO_LARGE"],
  ])("reads %s as %s", (status, code) => {
    expect(readSchemaImportError(failure(status), "preview")?.code).toBe(code);
  });

  it("reads the file-level 400s from their entries", () => {
    expect(
      readSchemaImportError(
        failure(400, [{ propertyName: "File", errorMessage: "Not an export" }]),
        "preview",
      )?.code,
    ).toBe("INVALID_FILE");
    expect(
      readSchemaImportError(
        failure(400, [{ propertyName: "ContentHash", errorMessage: "x" }]),
        "apply",
      )?.code,
    ).toBe("CONTENT_HASH_MISMATCH");
  });

  it("reads 409 with or without schema entries as a conflict", () => {
    expect(readSchemaImportError(failure(409), "apply")?.code).toBe("FILE_CHANGED");
    expect(
      readSchemaImportError(
        failure(409, [{ propertyName: "Order", errorMessage: "SCHEMA_CHANGED_AFTER_PREVIEW" }]),
        "apply",
      )?.code,
    ).toBe("SCHEMA_CHANGED_AFTER_PREVIEW");
  });

  it("tells a refused selection from a missing dependency on apply", () => {
    const names = ["Order", "Customer", "Old"];
    const read = (entries: { propertyName: string; errorMessage: string }[]) =>
      readSchemaImportError(failure(400, entries), "apply", names)?.code;
    expect(read([{ propertyName: "Old", errorMessage: "BLOCKED:invalid" }])).toBe(
      "SELECTION_INVALID",
    );
    expect(read([{ propertyName: "Order", errorMessage: "Customer" }])).toBe(
      "DEPENDENCY_NOT_SELECTED",
    );
    // The subset validator's SELECTION_INVALID: schema-named entries with validator text.
    expect(read([{ propertyName: "Order", errorMessage: "Field 'x' references Customer." }])).toBe(
      "SELECTION_INVALID",
    );
    expect(
      readSchemaImportError(
        failure(400, [{ propertyName: "Order", errorMessage: "Customer" }]),
        "apply",
      )?.code,
    ).toBe("SELECTION_INVALID");
  });

  it("uses the body's message code when the client hands over the whole body", () => {
    const error = new HttpError(400, {
      errors: { message: "SELECTION_INVALID", errors: [] } as never,
    });
    expect(readSchemaImportError(error, "apply")?.code).toBe("SELECTION_INVALID");
  });

  it("leaves everything else to the generic toast", () => {
    expect(readSchemaImportError(new Error("network"), "preview")).toBeNull();
    expect(readSchemaImportError(null, "preview")).toBeNull();
    expect(readSchemaImportError(failure(500), "preview")).toBeNull();
    expect(readSchemaImportError(failure(400), "apply")).toBeNull();
    expect(
      readSchemaImportError(
        failure(400, [{ propertyName: "FileId", errorMessage: "File_Id_Is_Required." }]),
        "apply",
      ),
    ).toBeNull();
    expect(
      readSchemaImportError(
        failure(400, [{ propertyName: "Order", errorMessage: "x" }]),
        "preview",
      ),
    ).toBeNull();
  });
});

describe("schemaImportErrorText", () => {
  it("gives each code its English message and details", () => {
    expect(schemaImportErrorText({ code: "FILE_TOO_LARGE", entries: [] }).message).toBe(
      "The file is larger than 5 MB.",
    );
    expect(schemaImportErrorText({ code: "FILE_NOT_FOUND", entries: [] }).message).toMatch(
      /could not be found/,
    );
    expect(schemaImportErrorText({ code: "CONTENT_HASH_MISMATCH", entries: [] }).message).toMatch(
      /changed after it was exported/,
    );
    expect(
      schemaImportErrorText({
        code: "INVALID_FILE",
        entries: [{ propertyName: "File", errorMessage: "Document[0]: no fields." }],
      }),
    ).toEqual({
      message: "This file is not a schema export file.",
      details: ["Document[0]: no fields."],
    });
    expect(
      schemaImportErrorText({
        code: "DEPENDENCY_NOT_SELECTED",
        entries: [{ propertyName: "Order", errorMessage: "Customer" }],
      }).details,
    ).toEqual(["Order requires Customer"]);
    expect(
      schemaImportErrorText({
        code: "SELECTION_INVALID",
        entries: [
          { propertyName: "Old", errorMessage: "BLOCKED:invalid" },
          { propertyName: "Gone", errorMessage: "SCHEMA_NOT_IN_FILE" },
          { propertyName: "Order", errorMessage: "Field total is not valid." },
        ],
      }).details,
    ).toEqual(["Old can no longer be imported", "Order: Field total is not valid."]);
    expect(schemaImportErrorText({ code: "FILE_CHANGED", entries: [] }).message).toBe(
      "The schemas changed after your review. Review the new changes.",
    );
  });
});
