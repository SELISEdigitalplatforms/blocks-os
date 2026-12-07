import { describe, expect, it } from "vitest";
import {
  transferErrorText,
  transferReasonText,
  transferWarningText,
} from "@/components/import-review";

describe("transferErrorText (H14)", () => {
  it.each([
    ["FILE_REQUIRED", undefined, "Choose a file to import."],
    [
      "FILE_TOO_LARGE",
      { maxBytes: 5242880, actualBytes: 6291456 },
      "The file is larger than 5.0 MB. Export fewer items.",
    ],
    ["INVALID_FILE", { index: 2 }, "This file is not a valid export file."],
    [
      "WRONG_FORMAT",
      { expected: "blocks.logic.workflow-export", actual: "blocks.logic.schedule-export" },
      "This file is not a blocks.logic.workflow-export export file.",
    ],
    [
      "UNSUPPORTED_VERSION",
      { version: 2, supported: 1 },
      "This file was made by a newer version and cannot be read here.",
    ],
    ["NO_ITEMS", undefined, "The file has no items to import."],
    [
      "TOO_MANY_ITEMS",
      { count: 1201, max: 200 },
      "The file has 1,201 items; at most 200 can be imported at once.",
    ],
    [
      "INVALID_CHOICES",
      { key: "7" },
      "The import choices do not match the file. Check the preview again.",
    ],
    ["EXPORT_NO_ITEMS", undefined, "There is nothing to export."],
    [
      "EXPORT_TOO_MANY_ITEMS",
      { count: 201, max: 200 },
      "201 items were selected; at most 200 can be exported at once.",
    ],
    [
      "EXPORT_TOO_LARGE",
      { maxBytes: 1024 },
      "The export is larger than 1.0 KB. Export fewer items.",
    ],
  ])("words %s", (code, values, expected) => {
    expect(transferErrorText({ code, values })).toBe(expected);
  });

  it("falls back for an unknown code", () => {
    expect(transferErrorText({ code: "SOMETHING_NEW" })).toBe("The file could not be imported.");
  });
});

describe("transferWarningText (H14)", () => {
  it.each([
    [
      { code: "SECRET_MISSING", values: { name: "stripe-key" } },
      "The secret stripe-key is not in this environment. Add a secret with this name in Blocks OS Secrets.",
    ],
    [
      { code: "SECRET_DUPLICATE", values: { name: "k" } },
      "More than one secret here is named k. Keep one so the right one is used.",
    ],
    [
      { code: "SECRET_CHECK_UNAVAILABLE" },
      "Secrets could not be checked right now. You can still import.",
    ],
    [
      { code: "VALUE_MASKED", field: "headers.Authorization" },
      "The value of headers.Authorization was hidden in the file. Set it after the import.",
    ],
    [
      { code: "VALUE_CLEARED", field: "body.token" },
      "The value of body.token was cleared when the file was exported. Set it after the import.",
    ],
    [
      { code: "LITERAL_CREDENTIAL", field: "query.api_key" },
      "query.api_key holds a credential as plain text. Use a secret instead.",
    ],
    [{ code: "SAME_NAME_EXISTS", values: { count: 2 } }, "2 items here already have this name."],
    [
      { code: "VALUE_DOES_NOT_FIT", field: "organizationId" },
      "The value of organizationId does not fit here. Choose another value.",
    ],
  ])("words %j", (warning, expected) => {
    expect(transferWarningText(warning)).toBe(expected);
  });

  it("falls back for an unknown code", () => {
    expect(transferWarningText({ code: "NEW_WARNING" })).toBe(
      "Check this row before you import it.",
    );
  });
});

describe("transferReasonText (H14)", () => {
  it.each([
    [
      "REFERENCE_MISSING",
      { kind: "secret", name: "stripe-key" },
      "The secret stripe-key does not exist here.",
    ],
    ["VALIDATION_FAILED", { field: "cron" }, "The value of cron is not valid."],
    ["CHOICE_NOT_ALLOWED", undefined, "This choice is not allowed for this row."],
    ["CREATE_FAILED", undefined, "This row could not be created."],
    ["SKIPPED_BY_USER", undefined, "Skipped."],
    [
      "EXPORT_TOO_LARGE",
      { maxBytes: 2048 },
      "The export is larger than 2.0 KB. Export fewer items.",
    ],
  ])("words %s", (code, values, expected) => {
    expect(transferReasonText(code, values)).toBe(expected);
  });

  it("falls back for an unknown row code", () => {
    expect(transferReasonText("INVALID_CRON")).toBe("This row could not be imported.");
  });
});
