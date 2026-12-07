import { describe, expect, it } from "vitest";
import { transferJobReasonText } from "@/components/data-transfer";
import texts from "@/i18n/os.data-transfer.en.json";

describe("transferJobReasonText", () => {
  it.each([
    ["QUEUE_FAILED", "The job could not be started. Try again."],
    ["HANDLER_MISSING", "This kind of transfer cannot run yet."],
    ["STORAGE_FAILED", "The file could not be saved or opened in storage. Try again."],
    ["INTERNAL_ERROR", "Something went wrong while the job ran. Try again."],
  ])("words the S2 code %s from os.data-transfer", (code, text) => {
    expect(transferJobReasonText(code)).toBe(text);
  });

  it("words the S1 limit codes without values, since a job row carries none", () => {
    expect(transferJobReasonText("EXPORT_TOO_LARGE")).toBe(
      "The export file is too large. Export fewer items.",
    );
    expect(transferJobReasonText("EXPORT_TOO_MANY_ITEMS")).toBe(
      "Too many items were selected. Export fewer items.",
    );
  });

  it("falls back to the S1 wording for other codes", () => {
    expect(transferJobReasonText("EXPORT_NO_ITEMS")).toBe("There is nothing to export.");
    expect(transferJobReasonText("REFERENCE_MISSING")).not.toBe("REFERENCE_MISSING");
  });

  it("gives the S1 unknown text for an unknown or missing code", () => {
    const unknown = transferJobReasonText("NOT_A_CODE");
    expect(unknown).toBe("This row could not be imported.");
    expect(transferJobReasonText(null)).toBe(unknown);
  });

  it("has every area and 6.9 code worded", () => {
    const keys = Object.keys(texts);
    for (const area of ["workflow", "scheduler", "logs", "traces"]) {
      expect(keys).toContain(`AREA.${area}`);
    }
    for (const code of ["QUEUE_FAILED", "HANDLER_MISSING", "STORAGE_FAILED", "INTERNAL_ERROR"]) {
      expect(keys).toContain(`REASON.${code}`);
    }
  });
});
