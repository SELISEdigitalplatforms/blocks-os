/*
 * Wire types of the transfer features (story #258), mirrors of `Blocks.DataTransfer.Contracts` on the server.
 * JSON values are `unknown`; dates are UTC ISO 8601 strings.
 */

export type JsonValue = unknown;

export type MaskedValue = {
  /** The item's zero-based index in `items`, as a string. */
  itemKey: string;
  field: string;
  kind: "masked" | "cleared";
};

export type EnvelopeSource = {
  environment: string;
  projectName: string;
};

export type UnwrappedEnvelope<TItem = Record<string, JsonValue>> = {
  format: string;
  /** 0 for a legacy file. */
  schemaVersion: number;
  isLegacy: boolean;
  exportedAt?: string | null;
  source?: EnvelopeSource | null;
  /** At the current version. */
  items: TItem[];
  /** Informational: the server recomputes them from the items. */
  secretNames: string[];
  maskedValues: MaskedValue[];
};

export type PreviewWarning = {
  code: string;
  field?: string | null;
  values?: Record<string, JsonValue> | null;
};

export type PreviewRequirement = {
  /** "secret" or a feature kind. */
  kind: string;
  name: string;
  /** null when it could not be checked. */
  exists?: boolean | null;
};

export type PreviewOption = {
  value: JsonValue;
  label?: string | null;
};

export type PreviewField = {
  /** The path in the item, e.g. "organizationId" or "webhook.url". */
  field: string;
  fileValue?: JsonValue;
  targetValue?: JsonValue;
  options?: PreviewOption[] | null;
  warning?: PreviewWarning | null;
};

export type PreviewRow = {
  /** The item's zero-based index in `items`, as a string. */
  key: string;
  name?: string | null;
  /** "changed" and "same": the item matches an item here (an area in update mode). */
  status: "new" | "changed" | "same" | "blocked";
  /** Set when blocked. */
  reasonCode?: string | null;
  warnings: PreviewWarning[];
  requires: PreviewRequirement[];
  /** The Keep + Check fields. */
  fields: PreviewField[];
  /** The matched item's id, for "changed" and "same". */
  targetId?: string | null;
  /** The matched item's hash; sent back with an update. */
  currentHash?: string | null;
  /** What an update would change. */
  changes?: FieldChange[];
  /** The matched item as it is here, for the side-by-side compare (absent when too large). */
  current?: Record<string, JsonValue> | null;
  /** The item as the import would save it over the matched one. */
  incoming?: Record<string, JsonValue> | null;
};

export type FieldChange = {
  /** The path, e.g. "name" or "nodes[<step id>].parameters.url". */
  field: string;
  /** The value here now. */
  mine?: JsonValue;
  /** The value after the import. */
  incoming?: JsonValue;
};

export type SecretNameCheck = {
  missing: string[];
  duplicates: string[];
  unavailable: boolean;
};

export type ImportPreview = {
  /** One per item, in item order. */
  rows: PreviewRow[];
  secrets: SecretNameCheck;
  /** Whether this area can update existing items. */
  mode?: "createOnly" | "createOrUpdate";
};

export type ImportPreviewRequest<TItem = Record<string, JsonValue>> = {
  items: TItem[];
  maskedValues: MaskedValue[];
  /** 0 for a legacy file, else the file's schemaVersion. */
  sourceVersion: number;
};

export type ImportRowChoice = {
  key: string;
  /** "update" and "copy" only for a "changed" or "same" row; "create" only for a "new" row. */
  action: "create" | "update" | "copy" | "skip";
  /** With "update": the preview's currentHash, so a changed item is not overwritten. */
  currentHash?: string | null;
  /** Keep + Check: the user's value per field; a field not listed keeps the file value. */
  fields?: Record<string, JsonValue> | null;
};

export type ImportApplyRequest<TItem = Record<string, JsonValue>> = ImportPreviewRequest<TItem> & {
  /** One per item key. */
  rows: ImportRowChoice[];
};

export type ImportWebhookUrl = {
  /** The new trigger node id, which is the webhook id. */
  nodeId: string;
  kind: "tenantInPath" | "tenantFromHeader";
  url: string;
};

export type ImportResultRow = {
  key: string;
  name?: string | null;
  outcome: "created" | "updated" | "skipped" | "failed";
  newId?: string | null;
  reasonCode?: string | null;
  values?: Record<string, JsonValue> | null;
  /** Workflows only. */
  webhookUrls?: ImportWebhookUrl[] | null;
};

export type ImportResult = {
  format: string;
  created: number;
  updated?: number;
  skipped: number;
  failed: number;
  /** One per item, in item order. */
  rows: ImportResultRow[];
};

/** The body of a refused transfer request. */
export type DataTransferError = {
  code: string;
  values?: Record<string, unknown>;
};
