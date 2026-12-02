import "@/modules/localization/i18n";
import { describe, expect, it } from "vitest";
import {
  DIALOG_ERROR_CODES,
  JOB_ERROR_CODES,
  dialogErrorText,
  errorStatus,
  exportErrorCode,
  jobErrorText,
} from "./export-error-text";

describe("export-tracker/export-error-text", () => {
  it.each([
    ["UNSUPPORTED_OUTPUT_TYPE", "This file format can't be exported. Choose JSON, XLSX or CSV."],
    ["INVALID_DATE_RANGE", "The start date must be on or before the end date."],
    [
      "NO_KNOWN_LANGUAGES",
      "None of the selected languages exist in this project any more. Go back and choose again.",
    ],
    [
      "NO_DEFAULT_LANGUAGE",
      "The project has no default language. Set one in Configure, then export again.",
    ],
  ])("maps the 400 code %s to its dialog text", (code, text) => {
    expect(dialogErrorText({ status: 400, errors: { Field: code } })).toEqual({ code, text });
  });

  it("C4: a failure without a code is the generic start failure", () => {
    expect(dialogErrorText({ status: 500, errors: { general: "Failed to fetch" } }).text).toBe(
      "The export could not be started. Try again.",
    );
    expect(dialogErrorText(new Error("boom")).code).toBeUndefined();
  });

  it("every dialog and job code has its own text", () => {
    for (const code of [...DIALOG_ERROR_CODES, ...JOB_ERROR_CODES]) {
      const text = jobErrorText(code, null);
      expect(text).not.toContain("EXPORT_ERRORS.");
      expect(text).not.toBe("The export failed. Try again.");
    }
  });

  it("the server's message wins over the mapped text, and an unknown code is generic", () => {
    expect(
      jobErrorText(
        "XLSX_CELL_TOO_LONG",
        "Key common/X has a de-DE value longer than Excel allows.",
      ),
    ).toBe("Key common/X has a de-DE value longer than Excel allows.");
    expect(jobErrorText("SOMETHING_NEW", undefined)).toBe("The export failed. Try again.");
    expect(jobErrorText(undefined, undefined)).toBe("The export failed. Try again.");
  });

  it("reads the status and the first known code of an HttpError", () => {
    expect(errorStatus({ status: 404, errors: {} })).toBe(404);
    expect(errorStatus("x")).toBeUndefined();
    expect(exportErrorCode({ errors: { other: "x", EndDate: "INVALID_DATE_RANGE" } })).toBe(
      "INVALID_DATE_RANGE",
    );
  });
});
