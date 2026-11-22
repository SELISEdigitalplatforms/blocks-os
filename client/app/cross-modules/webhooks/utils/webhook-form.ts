import { z } from "zod";
import { tStatic } from "@seliseblocks/genesis-os";
import {
  MIN_SECRET_LENGTH,
  WEBHOOK_ERROR_CODES,
  WEBHOOKS_I18N_MODULE,
} from "../constants/webhooks.constant";
import type { ISaveWebhookPayload, IWebhook } from "../models/webhook.model";

const text = (key: string, values?: Record<string, string | number>) =>
  tStatic(WEBHOOKS_I18N_MODULE, key, values);

/** Shown in front of the URL field. The field holds only what comes after it. */
export const HTTPS_PREFIX = "https://";

const LEADING_HTTPS = /^(?:https:\/\/|\/)+/i;
const ANY_SCHEME = /^[a-z][a-z\d+.-]*:\/\//i;

/**
 * What the URL field keeps: the URL without its leading "https://" (also when pasted or typed twice) or stray
 * leading slashes, since the prefix is shown in front of the field and added back on save. Another scheme
 * (http://) is kept, so the check can refuse it instead of silently turning it into https.
 */
export const stripHttpsPrefix = (value: string) => value.trimStart().replace(LEADING_HTTPS, "");

/** True when pasted text is a whole URL (it has a scheme), so it should replace the field, not join it. */
export const hasUrlScheme = (value: string) => ANY_SCHEME.test(value.trim());

/** The full URL sent to the server. */
export const toFullUrl = (value: string) => HTTPS_PREFIX + stripHttpsPrefix(value.trim());

const isValidHttpsUrl = (value: string) => {
  if (/\s/.test(value)) return false;
  try {
    return new URL(HTTPS_PREFIX + value).hostname.length > 0;
  } catch {
    return false;
  }
};

/** Create needs a secret of at least 32 characters; edit may leave it empty to keep the old one. */
export const createWebhookFormSchema = (isEdit: boolean) =>
  z.object({
    name: z.string().trim().min(1, text("FORM.NAME_REQUIRED")),
    url: z
      .string()
      .trim()
      .superRefine((value, ctx) => {
        const rest = stripHttpsPrefix(value);
        if (rest.length === 0) {
          ctx.addIssue({ code: "custom", message: text("FORM.URL_REQUIRED") });
        } else if (hasUrlScheme(rest)) {
          ctx.addIssue({ code: "custom", message: text("FORM.URL_MUST_BE_HTTPS") });
        } else if (!isValidHttpsUrl(rest)) {
          ctx.addIssue({ code: "custom", message: text("FORM.URL_INVALID") });
        }
      }),
    secret: z.string().superRefine((value, ctx) => {
      if (value.length === 0) {
        if (!isEdit) ctx.addIssue({ code: "custom", message: text("FORM.SECRET_REQUIRED") });
        return;
      }
      if (value.length < MIN_SECRET_LENGTH) {
        ctx.addIssue({
          code: "custom",
          message: text("FORM.SECRET_TOO_SHORT", { min: MIN_SECRET_LENGTH }),
        });
      }
    }),
    isActive: z.boolean(),
    actions: z.array(z.string()).min(1, text("FORM.ACTIONS_REQUIRED")),
  });

export type WebhookFormValues = z.infer<ReturnType<typeof createWebhookFormSchema>>;

export const emptyWebhookForm: WebhookFormValues = {
  name: "",
  url: "",
  secret: "",
  isActive: true,
  actions: [],
};

/** The secret is never loaded back: the API does not send it. The URL is loaded without "https://". */
export const toWebhookFormValues = (
  webhook: IWebhook | null | undefined,
  allowedActions: readonly string[],
): WebhookFormValues =>
  webhook
    ? {
        name: webhook.name,
        url: stripHttpsPrefix(webhook.url),
        secret: "",
        isActive: webhook.isActive,
        actions: webhook.actions.filter((name) => allowedActions.includes(name)),
      }
    : emptyWebhookForm;

/**
 * Actions the form cannot show (their Webhook switch is off now) are kept as they were: turning a switch off
 * must not silently remove the action from a webhook the admin edits for another reason.
 */
export const toSavePayload = (
  values: WebhookFormValues,
  webhook: IWebhook | null | undefined,
  allowedActions: readonly string[] = [],
): ISaveWebhookPayload => ({
  ...(webhook ? { id: webhook.id } : {}),
  name: values.name.trim(),
  url: toFullUrl(values.url),
  ...(values.secret ? { secret: values.secret } : {}),
  isActive: values.isActive,
  actions: [
    ...values.actions,
    ...(webhook?.actions ?? []).filter(
      (name) => !allowedActions.includes(name) && !values.actions.includes(name),
    ),
  ],
});

export type WebhookFormField = keyof WebhookFormValues;

/** Which form field a server error belongs to, and the message to show on it. */
export const fieldErrorForCode = (
  code: string,
): { field: WebhookFormField; message: string } | null => {
  switch (code) {
    case WEBHOOK_ERROR_CODES.NameRequired:
      return { field: "name", message: text("FORM.NAME_REQUIRED") };
    case WEBHOOK_ERROR_CODES.NameTaken:
      return { field: "name", message: text("ERRORS.WEBHOOK_NAME_TAKEN") };
    case WEBHOOK_ERROR_CODES.UrlNotAllowed:
      return { field: "url", message: text("ERRORS.URL_NOT_ALLOWED") };
    case WEBHOOK_ERROR_CODES.SecretRequired:
      return { field: "secret", message: text("FORM.SECRET_REQUIRED") };
    case WEBHOOK_ERROR_CODES.SecretInvalid:
      return {
        field: "secret",
        message: text("ERRORS.SECRET_INVALID", { min: MIN_SECRET_LENGTH }),
      };
    case WEBHOOK_ERROR_CODES.ActionsRequired:
      return { field: "actions", message: text("FORM.ACTIONS_REQUIRED") };
    case WEBHOOK_ERROR_CODES.ActionNotFound:
      return { field: "actions", message: text("ERRORS.ACTION_NOT_FOUND") };
    default:
      return null;
  }
};
