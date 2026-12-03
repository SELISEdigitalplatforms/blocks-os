import "@/modules/localization/i18n";
import { HttpError } from "@seliseblocks/genesis-os/lib";
import { describe, expect, it } from "vitest";
import tools from "@/modules/localization/i18n/localization.tools.en.json";
import {
  IMPORT_KEYS_ERROR_CODES,
  importKeysErrorText,
  importResultErrorText,
  placementOf,
  readImportKeysError,
  type ImportKeysErrorCode,
} from "./import-keys-errors";

const dictionary = tools as Record<string, string>;

describe("readImportKeysError", () => {
  it("reads the code from the field-keyed errors of an HttpError", () => {
    const error = new HttpError(400, { errors: { FileId: "TOO_MANY_KEYS" } });
    expect(readImportKeysError(error, "preview")).toEqual({ code: "TOO_MANY_KEYS", problems: [] });
  });

  it("reads problem lines from the errors map, capped at 20", () => {
    const problems = Array.from({ length: 25 }, (_, i) => ({ row: i + 1, message: `bad ${i}` }));
    const error = { status: 400, errors: { FileId: "INVALID_FILE", problems } };
    const read = readImportKeysError(error, "preview");
    expect(read?.code).toBe("INVALID_FILE");
    expect(read?.problems).toHaveLength(20);
    expect(read?.problems[0]).toEqual({ row: 1, message: "bad 0" });
  });

  it("reads problems sent as a JSON string or beside the errors", () => {
    expect(
      readImportKeysError(
        {
          status: 400,
          errors: { FileId: "MISSING_COLUMNS", Problems: '[{"Row":0,"Message":"KeyName"}]' },
        },
        "preview",
      )?.problems,
    ).toEqual([{ row: 0, message: "KeyName" }]);
    expect(
      readImportKeysError(
        {
          status: 400,
          errors: { FileId: "INVALID_FILE" },
          problems: [{ row: null, message: "x" }],
        },
        "preview",
      )?.problems,
    ).toEqual([{ row: null, message: "x" }]);
  });

  it("falls back on the status when the body has no known code", () => {
    expect(readImportKeysError({ status: 413, errors: {} }, "preview")?.code).toBe(
      "FILE_TOO_LARGE",
    );
    expect(readImportKeysError({ status: 404, errors: {} }, "preview")?.code).toBe(
      "FILE_NOT_FOUND",
    );
    expect(readImportKeysError({ status: 404, errors: {} }, "page")?.code).toBe("REVIEW_NOT_FOUND");
    expect(readImportKeysError({ status: 409, errors: {} }, "apply")?.code).toBe(
      "KEYS_CHANGED_AFTER_REVIEW",
    );
  });

  it("leaves transport, Storage and server failures to the generic toast", () => {
    expect(readImportKeysError(new Error("offline"), "preview")).toBeNull();
    expect(readImportKeysError("PRESIGNED_URL_FAILED", "preview")).toBeNull();
    expect(readImportKeysError({ status: 500, errors: { general: "boom" } }, "apply")).toBeNull();
    expect(
      readImportKeysError({ status: 400, errors: { File: "FILE_VERIFICATION_FAILED" } }, "preview"),
    ).toBeNull();
  });
});

describe("placementOf (SPEC21 §6 error mapping)", () => {
  const cases: [ImportKeysErrorCode, "preview" | "page" | "apply", string][] = [
    ["FILE_TOO_LARGE", "preview", "file-inline"],
    ["UNSUPPORTED_FILE_TYPE", "preview", "file-inline"],
    ["INVALID_FILE", "preview", "file-inline"],
    ["MISSING_COLUMNS", "preview", "file-inline"],
    ["EMPTY_FILE", "preview", "file-inline"],
    ["TOO_MANY_KEYS", "preview", "file-inline"],
    ["FILE_NOT_FOUND", "preview", "file-inline"],
    ["FILE_ID_REQUIRED", "preview", "file-inline"],
    ["FILE_DOWNLOAD_FAILED", "preview", "toast"],
    ["FILE_CHANGED", "apply", "re-review"],
    ["KEYS_CHANGED_AFTER_REVIEW", "apply", "re-review"],
    ["REVIEW_NOT_FOUND", "apply", "expired"],
    ["REVIEW_NOT_FOUND", "page", "expired"],
    ["REVIEW_ALREADY_APPLIED", "apply", "already-applied"],
    ["NOTHING_TO_IMPORT", "apply", "review-inline"],
    ["REVIEW_MISMATCH", "apply", "review-inline"],
    ["REVIEW_FILE_MISMATCH", "apply", "review-inline"],
    ["INVALID_REQUEST", "page", "toast"],
  ];
  it.each(cases)("%s on %s → %s", (code, stage, placement) => {
    expect(placementOf(code, stage)).toBe(placement);
  });
});

describe("texts", () => {
  it("has an English text for every code", () => {
    for (const code of IMPORT_KEYS_ERROR_CODES) {
      expect(dictionary[`IMPORT_KEYS_DIALOG.ERROR_${code}`], code).toBeTruthy();
      expect(importKeysErrorText({ code, problems: [] }).message).toBe(
        dictionary[`IMPORT_KEYS_DIALOG.ERROR_${code}`],
      );
    }
  });

  it("writes row problems as 'Row n: …' and missing columns by name", () => {
    expect(
      importKeysErrorText({ code: "INVALID_FILE", problems: [{ row: 12, message: "bad" }] })
        .details,
    ).toEqual(["Row 12: bad"]);
    expect(
      importKeysErrorText({ code: "MISSING_COLUMNS", problems: [{ row: 0, message: "KeyName" }] })
        .details,
    ).toEqual(["KeyName"]);
  });

  it("maps every worker errorCode, and anything else to the generic text", () => {
    for (const code of [
      "FILE_NOT_FOUND",
      "FILE_DOWNLOAD_FAILED",
      "FILE_TOO_LARGE",
      "UNSUPPORTED_FILE_TYPE",
      "INVALID_FILE",
      "MISSING_COLUMNS",
      "EMPTY_FILE",
      "TOO_MANY_KEYS",
      "FILE_CHANGED",
      "PARTIALLY_APPLIED",
      "IMPORT_FAILED",
    ]) {
      expect(importResultErrorText(code)).toBe(
        dictionary[`IMPORT_KEYS_DIALOG.RESULT_ERROR_${code}`],
      );
    }
    expect(importResultErrorText("SOMETHING_NEW")).toBe(
      dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_GENERIC"],
    );
    expect(importResultErrorText(null)).toBe(dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_GENERIC"]);
  });
});
