import "@/modules/localization/i18n";
import { HttpError } from "@seliseblocks/genesis-os/lib";
import { describe, expect, it } from "vitest";
import tools from "@/modules/localization/i18n/localization.tools.en.json";
import {
  IMPORT_KEYS_ERROR_CODES,
  importKeysErrorText,
  importResultErrorText,
  isStorageSizeRefusal,
  placementOf,
  readImportKeysError,
  readReviewFailure,
  readXlfFieldError,
  reviewFailureToastText,
  storageLimitErrorText,
  toLimitMb,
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
  const cases: [ImportKeysErrorCode, "preview" | "analysis" | "page" | "apply", string][] = [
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
    ["ANALYSIS_TIMED_OUT", "preview", "file-inline"],
    ["IMPORT_FAILED", "preview", "file-inline"],
    ["ANALYSIS_TIMED_OUT", "analysis", "file-inline"],
    ["FILE_DOWNLOAD_FAILED", "analysis", "file-inline"],
    ["MISSING_COLUMNS", "analysis", "file-inline"],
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
      "KEYS_CHANGED_AFTER_REVIEW",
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

describe("failed reviews (#305 §6.3, C2–C4)", () => {
  it("reads the code and problems of a failed status", () => {
    expect(
      readReviewFailure({
        errorCode: "MISSING_COLUMNS",
        problems: [{ row: 0, message: "KeyName" }],
      }),
    ).toEqual({ code: "MISSING_COLUMNS", problems: [{ row: 0, message: "KeyName" }] });
  });

  it("falls back on the errors map, and on IMPORT_FAILED for a code it does not know", () => {
    expect(
      readReviewFailure({
        errors: { FileId: "TOO_MANY_KEYS", Problems: '[{"Row":3,"Message":"x"}]' },
      }),
    ).toEqual({ code: "TOO_MANY_KEYS", problems: [{ row: 3, message: "x" }] });
    expect(readReviewFailure({ errorCode: "SOMETHING_NEW" })).toEqual({
      code: "IMPORT_FAILED",
      problems: [],
    });
  });

  it("says ANALYSIS_TIMED_OUT and IMPORT_FAILED in English", () => {
    expect(importKeysErrorText({ code: "ANALYSIS_TIMED_OUT", problems: [] }).message).toBe(
      "Analysing the file took too long. Try again.",
    );
    expect(importKeysErrorText({ code: "IMPORT_FAILED", problems: [] }).message).toBe(
      dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_IMPORT_FAILED"],
    );
  });

  it("gives the page toast a full sentence per code (#305 §4 Page notice)", () => {
    expect(reviewFailureToastText("MISSING_COLUMNS")).toBe("The file is missing required columns.");
    expect(reviewFailureToastText("TOO_MANY_KEYS")).toBe("The file has more than 50,000 keys.");
    expect(reviewFailureToastText("ANALYSIS_TIMED_OUT")).toBe(
      "Analysing the file took too long. Try again.",
    );
    expect(reviewFailureToastText("SOMETHING_NEW")).toBe(
      dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_GENERIC"],
    );
    expect(reviewFailureToastText(null)).toBe(
      dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_GENERIC"],
    );
  });
});

describe("storage limit (#305 C11)", () => {
  it("recognises Storage's size refusal at completion and at presign", () => {
    expect(isStorageSizeRefusal(new Error("actual_size_exceeds_maximum_allowed"))).toBe(true);
    expect(isStorageSizeRefusal({ SizeInBytes: "declared_size_exceeds_maximum_allowed" })).toBe(
      true,
    );
    expect(isStorageSizeRefusal(["actual_size_exceeds_maximum_allowed"])).toBe(true);
    expect(isStorageSizeRefusal(new Error("File failed verification"))).toBe(false);
    expect(isStorageSizeRefusal("Storage is down")).toBe(false);
    expect(isStorageSizeRefusal(null)).toBe(false);
  });

  it("names the limit when it is known", () => {
    expect(storageLimitErrorText(5 * 1024 * 1024)).toEqual({
      message:
        "This file is larger than your project's storage limit (5 MB). A project admin can raise it in Storage settings.",
      details: [],
    });
    expect(storageLimitErrorText(null).message).toBe(
      "This file is larger than your project's storage limit. A project admin can raise it in Storage settings.",
    );
  });

  it("writes limits in whole MB, rounded down, and in tenths below 1 MB", () => {
    expect(toLimitMb(50 * 1024 * 1024)).toBe(50);
    expect(toLimitMb(5.9 * 1024 * 1024)).toBe(5);
    expect(toLimitMb(512 * 1024)).toBe(0.5);
  });
});

describe("new limits (#305 C1, H12)", () => {
  it("names 50,000 keys and 49 MB in the refusal texts", () => {
    expect(dictionary["IMPORT_KEYS_DIALOG.ERROR_TOO_MANY_KEYS"]).toContain("50,000 keys");
    expect(dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_TOO_MANY_KEYS"]).toContain("50,000 keys");
    expect(dictionary["IMPORT_KEYS_DIALOG.ERROR_FILE_TOO_LARGE"]).toContain("49 MB");
    expect(dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_FILE_TOO_LARGE"]).toContain("49 MB");
  });

  it("says a KEYS_CHANGED_AFTER_REVIEW result wrote nothing (#305 §4 Done)", () => {
    expect(importResultErrorText("KEYS_CHANGED_AFTER_REVIEW")).toBe(
      "Keys changed after your review. Nothing was imported. Review the file again.",
    );
  });
});

describe("XLF settings errors (#416 §6.7, C1)", () => {
  it("places each XLF preview code on its field with its text", () => {
    const refused = (field: string, code: string) => ({ status: 400, errors: { [field]: code } });
    expect(readXlfFieldError(refused("XlfLanguage", "XLF_LANGUAGE_REQUIRED"))).toEqual({
      field: "language",
      message: dictionary["IMPORT_KEYS_DIALOG.ERROR_XLF_LANGUAGE_REQUIRED"],
    });
    expect(readXlfFieldError(refused("XlfLanguage", "XLF_LANGUAGE_UNKNOWN"))?.field).toBe(
      "language",
    );
    expect(readXlfFieldError(refused("XlfModule", "XLF_MODULE_REQUIRED"))?.field).toBe("module");
    expect(readXlfFieldError(refused("XlfModule", "XLF_MODULE_NOT_FOUND"))).toEqual({
      field: "module",
      message: dictionary["IMPORT_KEYS_DIALOG.ERROR_XLF_MODULE_NOT_FOUND"],
    });
    expect(readXlfFieldError(refused("XlfModule", "INVALID_REQUEST"))).toEqual({
      field: "module",
      message: dictionary["IMPORT_KEYS_DIALOG.ERROR_XLF_MODULE_INVALID"],
    });
  });

  it("leaves file errors and unknown codes to the existing placement", () => {
    expect(readXlfFieldError({ status: 400, errors: { FileId: "INVALID_FILE" } })).toBeNull();
    expect(readXlfFieldError({ status: 400, errors: { XlfModule: "SOMETHING_ELSE" } })).toBeNull();
    expect(readXlfFieldError(new Error("network"))).toBeNull();
    expect(placementOf("INVALID_FILE", "analysis")).toBe("file-inline");
    expect(placementOf("EMPTY_FILE", "preview")).toBe("file-inline");
    expect(placementOf("TOO_MANY_KEYS", "preview")).toBe("file-inline");
  });

  it("has a result text for a direct XLF import the worker refused (C9)", () => {
    expect(importResultErrorText("XLF_REVIEW_REQUIRED")).toBe(
      dictionary["IMPORT_KEYS_DIALOG.RESULT_ERROR_XLF_REVIEW_REQUIRED"],
    );
  });
});
