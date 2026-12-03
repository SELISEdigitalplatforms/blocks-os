import { tStatic } from "@seliseblocks/genesis-os/i18n";

/**
 * Console actions whose effect reaches the published language (UILM) files only after
 * "Publish Changes". The console never sends `shouldPublish`, so every one of these writes to the
 * database now and to the files on the next publish. Actions that change nothing in the files
 * (routes, glossary tags, default language, export, glossary and webhook settings) are left out on
 * purpose and get no hint.
 */
export const PUBLISH_IMPACT_ACTIONS = [
  "key.create",
  "key.save",
  "key.edit-translation",
  "key.bulk-edit",
  "key.delete",
  "key.bulk-delete",
  "key.translate",
  "key.bulk-translate",
  "key.translate-all",
  "key.import",
  "key.revert",
  "module.create",
  "module.rename",
  "module.delete",
  "language.add",
  "language.delete",
] as const;

export type PublishImpactAction = (typeof PUBLISH_IMPACT_ACTIONS)[number];

export const PUBLISH_IMPACT: Readonly<Record<PublishImpactAction, "needs-publish">> = Object.freeze(
  Object.fromEntries(PUBLISH_IMPACT_ACTIONS.map((action) => [action, "needs-publish"])) as Record<
    PublishImpactAction,
    "needs-publish"
  >,
);

export const needsPublish = (action: string): action is PublishImpactAction =>
  Object.hasOwn(PUBLISH_IMPACT, action);

const SHARED_MODULE = "localization.shared";

/** Ends a success toast's description with the publish reminder. */
export const withPublishReminder = (description: string): string => {
  const reminder = tStatic(SHARED_MODULE, "PUBLISH_IMPACT.TOAST_REMINDER");
  if (!description) return reminder;
  const sentence = /[.!?…]$/.test(description.trimEnd())
    ? description.trimEnd()
    : `${description.trimEnd()}.`;
  return `${sentence} ${reminder}`;
};
