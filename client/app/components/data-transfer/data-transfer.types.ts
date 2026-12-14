/*
 * Wire types of the shared transfer job notifications (story #258 S2, spec 6.7).
 */

export type TransferArea = "workflow" | "scheduler" | "logs" | "traces";

export type TransferKind = "export" | "import";

export type TransferStatus = "Queued" | "Running" | "Ready" | "Done" | "Failed" | "Expired";

export const TRANSFER_AREAS: readonly TransferArea[] = ["workflow", "scheduler", "logs", "traces"];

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
