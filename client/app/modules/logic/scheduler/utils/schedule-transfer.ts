import { tStatic } from "@seliseblocks/genesis-os";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import {
  transferErrorText,
  transferReasonText,
  transferWarningText,
  type JsonValue,
  type PreviewField,
  type PreviewRow,
  type PreviewWarning,
} from "@/components/import-review";
import { isParseableUrl } from "@/modules/logic/lib/url";
import { validateCronExpression } from "@/modules/logic/scheduler/components/schedule-form-dialog/cron-validation";
import { payloadJsonError } from "@/modules/logic/scheduler/utils/payload-var-token";
import { UTC } from "@/modules/logic/scheduler/utils/timezone";

/*
 * Schedule export and import (story #258 S4): the wording of the Scheduler codes and the Keep + Check field edits.
 * Shared codes keep S1's wording.
 */

const LOGIC_SCHEDULER_MODULE = "logic.scheduler";

const ERROR_CODES = new Set(["EXPORT_SELECTION_INVALID", "SCHEDULE_NOT_FOUND"]);

const REASON_CODES = new Set([
  "ITEM_INVALID",
  "NAME_REQUIRED",
  "CRON_INVALID",
  "TIME_ZONE_INVALID",
  "URL_INVALID",
  "DATE_RANGE_INVALID",
]);

const text = (key: string, values?: Record<string, string | number>) =>
  tStatic(LOGIC_SCHEDULER_MODULE, `SCHEDULE_TRANSFER.${key}`, values);

const utilText = (key: string, values?: Record<string, string>) =>
  tStatic(LOGIC_SCHEDULER_MODULE, `UTILS.${key}`, values);

/** The text of a refused export or import request: Scheduler codes here, shared codes as S1 words them. */
export const scheduleTransferErrorText = (error: unknown): string => {
  const body = transferErrorBody(error);
  if (body && ERROR_CODES.has(body.code)) return text(`ERROR.${body.code}`);
  return transferErrorText(body ?? { code: "" });
};

const WARNING_CODES = new Set(["ORGANIZATION_NOT_FOUND", "SAME_NAME_EXISTS"]);

/** The text of a preview warning. The server sends `SAME_NAME_EXISTS` without a count, so it is worded here. */
export const scheduleWarningText = (warning: PreviewWarning): string =>
  WARNING_CODES.has(warning.code) ? text(`WARNING.${warning.code}`) : transferWarningText(warning);

/** The text of a blocked preview row. */
export const scheduleBlockedText = (reasonCode: string | null | undefined): string =>
  reasonCode && REASON_CODES.has(reasonCode)
    ? text(`REASON.${reasonCode}`)
    : transferReasonText(reasonCode ?? "");

/** The Keep + Check fields the user may change (spec 6.5); any other field is shown, not editable. */
export const EDITABLE_FIELDS = new Set([
  "organizationId",
  "payload",
  "webhook.url",
  "webhook.headers",
  "cronExpression",
  "timeZone",
  "startDate",
  "endDate",
]);

/** The editor text of a field's file value. */
export const fieldText = (field: PreviewField): string => {
  const value = field.fileValue;
  if (field.field === "webhook.headers") return JSON.stringify(value ?? {}, null, 2);
  if (field.field === "timeZone") return typeof value === "string" && value ? value : UTC;
  if (value === null || value === undefined) return "";
  return typeof value === "string" ? value : JSON.stringify(value);
};

const parseHeaders = (value: string): Record<string, string> | null => {
  try {
    const parsed: unknown = JSON.parse(value || "{}");
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return null;
    const entries = Object.entries(parsed);
    return entries.every(([, item]) => typeof item === "string")
      ? (Object.fromEntries(entries) as Record<string, string>)
      : null;
  } catch {
    return null;
  }
};

/** The value sent for an edited field. */
export const fieldValue = (field: string, value: string): JsonValue => {
  if (field === "webhook.headers") return parseHeaders(value);
  if (field === "startDate" || field === "endDate") return value.trim() || null;
  return value;
};

const isDate = (value: string) => !Number.isNaN(Date.parse(value));

/** The error of an edited value, with the create form's wording where it has one. */
export const fieldError = (field: string, value: string): string | null => {
  switch (field) {
    case "payload": {
      const error = payloadJsonError(value);
      if (error === "bare-token") {
        return utilText("PAYLOAD_VARIABLE_NEEDS_QUOTES", { token: "{{$VAR.name}}" });
      }
      return error ? utilText("PAYLOAD_MUST_BE_VALID") : null;
    }
    case "webhook.url":
      if (!value) return utilText("WEBHOOK_URL_IS_REQUIRED");
      return isParseableUrl(value) ? null : utilText("ENTER_A_VALID_URL");
    case "cronExpression":
      return value ? validateCronExpression(value) : utilText("CRON_EXPRESSION_IS_REQUIRED");
    case "webhook.headers":
      return parseHeaders(value) ? null : text("HEADERS_INVALID");
    case "startDate":
    case "endDate":
      return !value.trim() || isDate(value) ? null : text("DATE_INVALID");
    default:
      return null;
  }
};

/** The user's edits of one row: field → editor text. */
export type FieldDrafts = Record<string, string>;

/** The edited fields of a row whose text differs from the file value, as sent in the row choice. */
export const changedFields = (
  row: PreviewRow,
  drafts: FieldDrafts | undefined,
): Record<string, JsonValue> | undefined => {
  const changed = row.fields.filter(
    (field) =>
      EDITABLE_FIELDS.has(field.field) &&
      drafts?.[field.field] !== undefined &&
      drafts[field.field] !== fieldText(field),
  );
  if (!changed.length) return undefined;
  return Object.fromEntries(
    changed.map((field) => [field.field, fieldValue(field.field, drafts![field.field])]),
  );
};

/** The errors of a row's edited values (field → text), including an end date before the start date. */
export const rowErrors = (row: PreviewRow, drafts: FieldDrafts | undefined): FieldDrafts => {
  const errors: FieldDrafts = {};
  if (!drafts) return errors;
  for (const [field, value] of Object.entries(drafts)) {
    const error = fieldError(field, value);
    if (error) errors[field] = error;
  }
  if (drafts.startDate === undefined && drafts.endDate === undefined) return errors;
  const current = (name: string) => {
    const field = row.fields.find((item) => item.field === name);
    return drafts[name] ?? (field ? fieldText(field) : "");
  };
  const start = current("startDate").trim();
  const end = current("endDate").trim();
  if (!errors.endDate && start && end && isDate(start) && isDate(end)) {
    if (Date.parse(end) < Date.parse(start)) errors.endDate = utilText("END_DATE_MUST_BE");
  }
  return errors;
};
