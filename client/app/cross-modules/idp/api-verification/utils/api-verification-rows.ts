import { SERVICE_LABELS } from "../constants/api-verification.constant";
import type {
  ApiVerificationChoice,
  ApiVerificationField,
  IApiVerificationItem,
} from "../models/api-verification.model";

export const CHECK_FIELDS = ["requireCaptcha", "requireMfa"] as const;
export const OPTION_FIELDS = ["allowUserless", "allowBackground"] as const;
export type CheckField = (typeof CHECK_FIELDS)[number];
export type OptionField = (typeof OPTION_FIELDS)[number];

/** "blocks-os" for blocks-os; other services as stored. */
export const serviceLabel = (service: string) => SERVICE_LABELS[service] ?? service;

export const choiceOf = (api: ApiVerificationChoice): ApiVerificationChoice => ({
  requireCaptcha: api.requireCaptcha,
  requireMfa: api.requireMfa,
  allowUserless: api.allowUserless,
  allowBackground: api.allowBackground,
});

export const hasCheck = (choice: ApiVerificationChoice) =>
  choice.requireCaptcha || choice.requireMfa;

/** Sorted by service, then API name. */
export const sortApis = (apis: readonly IApiVerificationItem[]) =>
  [...apis].sort(
    (a, b) =>
      serviceLabel(a.service).localeCompare(serviceLabel(b.service)) ||
      a.apiName.localeCompare(b.apiName),
  );

/** The services in the list, by their shown name, for the service filter. */
export const servicesOf = (apis: readonly IApiVerificationItem[]) =>
  [...new Set(apis.map((api) => api.service))].sort((a, b) =>
    serviceLabel(a).localeCompare(serviceLabel(b)),
  );

/** Rows matching both the search (API name or service) and the service filter ("" for all). */
export const filterApis = (
  apis: readonly IApiVerificationItem[],
  search: string,
  service: string,
) => {
  const text = search.trim().toLowerCase();
  return apis.filter(
    (api) =>
      (!service || api.service === service) &&
      (!text ||
        api.apiName.toLowerCase().includes(text) ||
        api.service.toLowerCase().includes(text) ||
        serviceLabel(api.service).toLowerCase().includes(text)),
  );
};

/** The rule after one switch: the last check going off also resets both options (it is a delete). */
export const nextChoice = (
  api: ApiVerificationChoice,
  field: ApiVerificationField,
  on: boolean,
): ApiVerificationChoice => {
  const next = { ...choiceOf(api), [field]: on };
  return hasCheck(next) ? next : { ...next, allowUserless: false, allowBackground: false };
};

export interface ApiVerificationPermissions {
  canSave: boolean;
  canDelete: boolean;
}

export interface ApiVerificationAvailability {
  captchaAvailable: boolean;
  mfaAvailable: boolean;
}

/** Why a switch is disabled; null when it can be used. */
export type SwitchBlock =
  "view-only" | "needs-delete" | "delete-only" | "not-configured" | "only-off" | null;

const supports = (api: IApiVerificationItem, field: CheckField) =>
  api.inCatalog && (field === "requireCaptcha" ? api.supportsCaptcha : api.supportsMfa);

/** Whether a check's switch is shown: supported, or still on (spec §4.1). */
export const showsCheck = (api: IApiVerificationItem, field: CheckField) =>
  supports(api, field) || api[field];

/** Whether the two options are shown: only while a check is on, never for a public API. */
export const showsOptions = (api: IApiVerificationItem) => hasCheck(api) && !api.isPublic;

/** A check that is on but no longer offered (or whose API left the list) can only go off. */
export const isCheckLeftOver = (api: IApiVerificationItem, field: CheckField) =>
  api[field] && !supports(api, field);

/**
 * Whether one switch may be flipped, by the operation the flip needs (spec §4.2): the last check
 * going off is a delete; anything else is a save.
 */
export const switchBlock = (
  api: IApiVerificationItem,
  field: ApiVerificationField,
  permissions: ApiVerificationPermissions,
  availability: ApiVerificationAvailability,
): SwitchBlock => {
  const on = api[field];
  const isDelete = on && !hasCheck(nextChoice(api, field, false));
  if (!permissions.canSave && !permissions.canDelete) return "view-only";
  if (isDelete) return permissions.canDelete ? null : "needs-delete";
  if (!permissions.canSave) return "delete-only";
  if (on) return null;
  if (field === "requireCaptcha" || field === "requireMfa")
    return checkOnBlock(api, field, availability);
  // An option of an API that left the list can only go off.
  return api.inCatalog ? null : "only-off";
};

/** Switching a check on: it must be supported and configured. */
const checkOnBlock = (
  api: IApiVerificationItem,
  field: CheckField,
  availability: ApiVerificationAvailability,
): SwitchBlock => {
  if (!supports(api, field)) return "only-off";
  const available =
    field === "requireCaptcha" ? availability.captchaAvailable : availability.mfaAvailable;
  return available ? null : "not-configured";
};
