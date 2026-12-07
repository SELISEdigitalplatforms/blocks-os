import { describe, expect, it } from "vitest";
import type { PreviewRow } from "@/components/import-review";
import {
  changedFields,
  fieldText,
  rowErrors,
  scheduleBlockedText,
  scheduleTransferErrorText,
  scheduleWarningText,
} from "@/modules/logic/scheduler/utils/schedule-transfer";

const refused = (code: string, values?: Record<string, unknown>) => ({ errors: { code, values } });

const row = (): PreviewRow => ({
  key: "0",
  name: "Nightly sync",
  status: "new",
  warnings: [],
  requires: [],
  fields: [
    { field: "organizationId", fileValue: "default", options: [{ value: "default" }] },
    { field: "payload", fileValue: '{"t":"{{$VAR.apiToken}}"}' },
    { field: "webhook.url", fileValue: "https://example.com/hook" },
    { field: "webhook.headers", fileValue: { "X-Api-Key": "***" } },
    { field: "cronExpression", fileValue: "0 2 * * *" },
    { field: "timeZone", fileValue: null },
    { field: "startDate", fileValue: "2026-12-01T00:00:00.0000000Z" },
    { field: "endDate", fileValue: null },
    { field: "name", fileValue: "Nightly sync" },
  ],
});

describe("schedule transfer texts (C22)", () => {
  it("words Scheduler request codes in logic.scheduler and shared codes with S1's wording", () => {
    expect(scheduleTransferErrorText(refused("EXPORT_SELECTION_INVALID"))).toBe(
      "Select the schedules to export.",
    );
    expect(scheduleTransferErrorText(refused("SCHEDULE_NOT_FOUND", { itemIds: ["x"] }))).toBe(
      "Some selected schedules were not found. Refresh the list and try again.",
    );
    expect(
      scheduleTransferErrorText(
        refused("WRONG_FORMAT", { expected: "blocks.logic.schedule-export" }),
      ),
    ).toBe("This file is not a blocks.logic.schedule-export export file.");
    expect(scheduleTransferErrorText(new Error("offline"))).toBe("The file could not be imported.");
  });

  it("C1–C5: words every blocked reason; unknown codes fall back to S1", () => {
    expect(scheduleBlockedText("CRON_INVALID")).toBe(
      "The cron expression is not a valid 5-field cron.",
    );
    expect(scheduleBlockedText("TIME_ZONE_INVALID")).toBe("The time zone is not recognised.");
    expect(scheduleBlockedText("ITEM_INVALID")).toBe(
      "This schedule is not valid in the file and cannot be imported.",
    );
    expect(scheduleBlockedText("URL_INVALID")).toBe(
      "The webhook URL is not a valid http or https URL.",
    );
    expect(scheduleBlockedText("DATE_RANGE_INVALID")).toBe(
      "The end date is before the start date.",
    );
    expect(scheduleBlockedText("NAME_REQUIRED")).toBe("The schedule has no name.");
    expect(scheduleBlockedText("CHOICE_NOT_ALLOWED")).toBe(
      "This choice is not allowed for this row.",
    );
  });

  it("words the organization and same-name warnings here and shared warnings with S1's wording", () => {
    expect(scheduleWarningText({ code: "SAME_NAME_EXISTS", field: "name" })).toBe(
      "A schedule with this name already exists here. Both will be kept.",
    );
    expect(scheduleWarningText({ code: "ORGANIZATION_NOT_FOUND", field: "organizationId" })).toBe(
      "This organization is not here. Choose another one, or the row will fail.",
    );
    expect(scheduleWarningText({ code: "VALUE_MASKED", field: "webhook.headers.X-Api-Key" })).toBe(
      "The value of webhook.headers.X-Api-Key was hidden in the file. Set it after the import.",
    );
  });
});

describe("Keep + Check edits", () => {
  it("shows the file value as editor text (headers as JSON, no zone as UTC, null as empty)", () => {
    const [, , , headers, , timeZone, , endDate] = row().fields;
    expect(fieldText(headers)).toBe('{\n  "X-Api-Key": "***"\n}');
    expect(fieldText(timeZone)).toBe("UTC");
    expect(fieldText(endDate)).toBe("");
  });

  it("sends only edited editable fields, as values of their type", () => {
    const r = row();
    expect(changedFields(r, undefined)).toBeUndefined();
    expect(changedFields(r, { "webhook.url": "https://example.com/hook" })).toBeUndefined();
    expect(
      changedFields(r, {
        "webhook.url": "https://example.com/hook2",
        "webhook.headers": '{"X-Api-Key":"abc"}',
        endDate: "  ",
        startDate: "",
        timeZone: "Asia/Dhaka",
        name: "Other",
      }),
    ).toEqual({
      "webhook.url": "https://example.com/hook2",
      "webhook.headers": { "X-Api-Key": "abc" },
      startDate: null,
      endDate: null,
      timeZone: "Asia/Dhaka",
    });
  });

  it("checks edited values with the create form's validators", () => {
    const r = row();
    expect(rowErrors(r, undefined)).toEqual({});
    expect(
      rowErrors(r, {
        "webhook.url": "not a url",
        cronExpression: "0 0 9 * * *",
        payload: "{bad",
        "webhook.headers": '{"a":1}',
        startDate: "soon",
      }),
    ).toEqual({
      "webhook.url": "Enter a valid URL",
      cronExpression: expect.any(String),
      payload: "Payload must be valid JSON",
      "webhook.headers": "Headers must be a JSON object of text values.",
      startDate: "Enter a valid date, such as 2026-12-01T00:00:00Z.",
    });
    expect(rowErrors(r, { "webhook.url": "" })).toEqual({
      "webhook.url": "Webhook URL is required",
    });
    expect(rowErrors(r, { endDate: "2026-11-01T00:00:00Z" })).toEqual({
      endDate: "End date must be after start date",
    });
    expect(rowErrors(r, { endDate: "2027-01-01T00:00:00Z" })).toEqual({});
  });
});

describe("C22: transfer text comes from logic.scheduler", () => {
  it("every SCHEDULE_TRANSFER key used in the scheduler sources exists in logic.scheduler.en.json", async () => {
    const texts = (await import("@/modules/logic/i18n/logic.scheduler.en.json")).default as Record<
      string,
      string
    >;
    const sources = import.meta.glob(
      ["/app/modules/logic/scheduler/**/*.{ts,tsx}", "!**/*.test.*"],
      { query: "?raw", import: "default", eager: true },
    ) as Record<string, string>;
    const used = new Set(
      Object.values(sources).flatMap((source) =>
        [...source.matchAll(/SCHEDULE_TRANSFER\.[A-Z_.]+[A-Z_]/g)].map((match) => match[0]),
      ),
    );
    expect(used.size).toBeGreaterThan(20);
    for (const key of used) expect(texts, key).toHaveProperty([key]);
  });
});
