/*
 * Wire types of the shared transfer job notifications (story #258 S2, spec 6.7).
 */

export type TransferArea =
  | "workflow"
  | "scheduler"
  | "localization"
  | "glossary"
  | "mail-template"
  | "notification-config"
  | "actions"
  | "webhooks"
  | "push-settings"
  | "api-endpoint-settings"
  | "storage-config"
  | "platform-data-access"
  | "iam"
  | "integrations";

export type TransferKind = "export" | "import";

export type TransferStatus = "Queued" | "Running" | "Ready" | "Done" | "Failed";

export const TRANSFER_AREAS: readonly TransferArea[] = [
  "workflow",
  "scheduler",
  "localization",
  "glossary",
  "mail-template",
  "notification-config",
  "actions",
  "webhooks",
  "push-settings",
  "api-endpoint-settings",
  "storage-config",
  "platform-data-access",
  "iam",
  "integrations",
];

/** The payload of the `export-finished` and `import-finished` notifications. */
export type TransferNotificationPayload = {
  jobId: string;
  projectKey: string;
  area: TransferArea;
  kind: TransferKind;
  status: TransferStatus;
  reasonCode: string | null;
  /** The export file in project storage; set when an export is Ready. */
  fileId: string | null;
};
