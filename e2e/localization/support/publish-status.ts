/**
 * SPEC19: console actions that reach the language files only after "Publish Changes" end their
 * success toast with this reminder (client `constants/publish-impact.ts`).
 */
export const PUBLISH_REMINDER = "Publish changes to update the language files.";

/** A success toast text as the console shows it for an action that needs a publish. */
export const withPublishReminder = (text: string) =>
  `${/[.!?…]$/.test(text) ? text : `${text}.`} ${PUBLISH_REMINDER}`;

export const NEEDS_PUBLISH = "Needs publish";
export const NEEDS_PUBLISH_TOOLTIP =
  "Saved now, but apps see it only after you click Publish Changes on the Translations page.";

/** The `data-publish-status` values of the Publish Changes button. */
export type PublishStatusKind = "unknown" | "clean" | "pending" | "publishing" | "failed";
