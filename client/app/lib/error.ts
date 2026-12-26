import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.shared";

/** Access grant: the server refused a grant the caller does not hold (HTTP 403). */
export const ACCESS_GRANT_NOT_ALLOWED = "Access_Grant_Not_Allowed";
export const getAccessGrantNotAllowedMessage = () =>
  tStatic(I18N_MODULE, "ERROR.ACCESS_GRANT_NOT_ALLOWED");

/** Member access check: the caller does not hold the operation in this environment (HTTP 403). */
export const FEATURE_ACCESS_DENIED_MESSAGE = "Forbidden: Feature_Access_Denied";
export const getFeatureAccessDeniedMessage = () =>
  tStatic(I18N_MODULE, "ERROR.FEATURE_ACCESS_DENIED");

/** Migration: Full access is needed in both environments (`migration_needs_full_access`). */
export const MIGRATION_NEEDS_FULL_ACCESS = "migration_needs_full_access";
export const getMigrationNeedsFullAccessMessage = () =>
  tStatic(I18N_MODULE, "ERROR.MIGRATION_NEEDS_FULL_ACCESS");

/** Messages every toast gets, so no screen has to map these server keys itself. */
const defaultErrorMessages = (): Record<string, string> => ({
  [ACCESS_GRANT_NOT_ALLOWED]: getAccessGrantNotAllowedMessage(),
  [FEATURE_ACCESS_DENIED_MESSAGE]: getFeatureAccessDeniedMessage(),
  Feature_Access_Denied: getFeatureAccessDeniedMessage(),
  [MIGRATION_NEEDS_FULL_ACCESS]: getMigrationNeedsFullAccessMessage(),
});

export const isErrorWithErrors = (
  error: unknown,
): error is { errors: Record<string, string | string[]> } => {
  return (
    typeof error === "object" &&
    error !== null &&
    "errors" in error &&
    typeof (error as { errors: unknown }).errors === "object" &&
    (error as { errors: unknown }).errors !== null
  );
};

/** True when a rejected request carries the access-grant refusal, as key or value. */
export const isAccessGrantRefused = (error: unknown): boolean => {
  if (!isErrorWithErrors(error)) return false;
  return Object.entries(error.errors).some(([key, value]) => {
    if (key === ACCESS_GRANT_NOT_ALLOWED) return true;
    return Array.isArray(value)
      ? value.includes(ACCESS_GRANT_NOT_ALLOWED)
      : value === ACCESS_GRANT_NOT_ALLOWED;
  });
};

export const hasErrorCode = (errors: Record<string, string | string[]>, code: string): boolean => {
  const value = errors[code];
  if (value === undefined || value === null) return false;
  if (typeof value === "string") return value.length > 0;
  return value.length > 0;
};

// The message for one error entry, or null when it has none to show.
const entryMessage = (
  key: string,
  value: string | string[],
  messageMap: Record<string, string>,
): string | null => {
  // Value before key. Server errors that carry a reason code put it in the value and reuse a
  // small set of category keys, so a key lookup cannot tell those reasons apart -- "forbidden"
  // alone covers five different ones on the IAM archive endpoints. Key lookup is kept as the
  // fallback so callers that map by key are unaffected.
  if (typeof value === "string" && messageMap[value]) return messageMap[value];
  if (messageMap[key]) return messageMap[key];

  if (typeof value === "string") {
    // A blank value used to be pushed verbatim, which rendered an empty toast line. Skipping it
    // lets the "Something went wrong." fallback below take over.
    return value.trim().length > 0 ? value : null;
  }
  if (!Array.isArray(value) || value.length === 0) return null;
  // Map each element, not the joined string: ASP.NET dictionaries can carry the reason codes
  // as a string[], and joining first meant the map never saw them.
  const mapped = value
    .filter((item) => typeof item === "string" && item.trim().length > 0)
    .map((item) => messageMap[item] ?? item);
  return mapped.length ? mapped.join(", ") : null;
};

// The mail send routes answer a failure with its code twice: inside the `Send` sentence and on
// its own `Code` key, which is there for callers that branch on it. A `Code` entry whose text
// already appears in another entry's message would repeat the code in the toast, so it is left
// out. A `Code` that appears in no other message is still shown.
const CODE_KEY = "Code";

const isRepeatedCode = (
  key: string,
  value: string | string[],
  rendered: Array<[string, string]>,
): boolean => {
  if (key !== CODE_KEY || typeof value !== "string" || value.trim().length === 0) return false;
  return rendered.some(([other, message]) => other !== key && message.includes(value));
};

export const getErrorMessage = (
  error: Record<string, string | string[]>,
  messageMap: Record<string, string> = {},
): string | string[] => {
  if (!error || Object.keys(error).length === 0) {
    return tStatic(I18N_MODULE, "ERROR.SOMETHING_WENT_WRONG");
  }

  const rendered: Array<[string, string]> = [];
  for (const key in error) {
    const message = entryMessage(key, error[key], messageMap);
    if (message !== null) rendered.push([key, message]);
  }

  const messages = rendered
    .filter(([key]) => !isRepeatedCode(key, error[key], rendered))
    .map(([, message]) => message);

  return messages.length ? messages : tStatic(I18N_MODULE, "ERROR.SOMETHING_WENT_WRONG");
};

export const handleErrorMessages = (
  errors: unknown,
  customMessages?: Record<string, string>,
): string | string[] => {
  if (typeof errors === "string") return errors;

  // A list of messages (the data console's `{ isSuccess: false, errors: ["..."] }` answers).
  if (Array.isArray(errors)) {
    const messages = errors.filter((e): e is string => typeof e === "string");
    return messages.length ? messages : tStatic(I18N_MODULE, "ERROR.UNEXPECTED");
  }

  if (errors && typeof errors === "object") {
    return getErrorMessage(errors as Record<string, string | string[]>, {
      ...defaultErrorMessages(),
      ...customMessages,
    });
  }

  return tStatic(I18N_MODULE, "ERROR.UNEXPECTED");
};
