import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { mapIndexRelatedErrorMessage } from "@/modules/data/data-gateway/utils/schema-index.utils";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

const REASON_KEYS: Record<string, string> = {
  invalid: "REASON_INVALID",
  reservedCollectionName: "REASON_RESERVED_COLLECTION_NAME",
  collectionNameConflict: "REASON_COLLECTION_NAME_CONFLICT",
  duplicateInFile: "REASON_DUPLICATE_IN_FILE",
  ambiguousMatch: "REASON_AMBIGUOUS_MATCH",
  dependencyBlocked: "REASON_DEPENDENCY_BLOCKED",
};

/** The English text of a blocked row's reason code; an unknown code reads as a generic block. */
export const blockedReasonText = (reasonCode: string | null | undefined): string =>
  tStatic(
    DATA_GATEWAY_SCHEMA_MODULE,
    `IMPORT_SCHEMA_MODAL.${REASON_KEYS[reasonCode ?? ""] ?? "REASON_UNKNOWN"}`,
  );

const SKIPPED_BLOCKED_PREFIX = "blocked:";

/** The reason a schema was skipped by the import job: changed after the review, or now blocked. */
export const skippedReasonText = (reason: string): string => {
  if (reason === "changedAfterPreview") {
    return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "IMPORT_SCHEMA_MODAL.SKIPPED_CHANGED_AFTER_PREVIEW");
  }
  if (reason.startsWith(SKIPPED_BLOCKED_PREFIX))
    return blockedReasonText(reason.slice(SKIPPED_BLOCKED_PREFIX.length));
  return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "IMPORT_SCHEMA_MODAL.SKIPPED_UNKNOWN");
};

/** Why an index call of the import failed: a schema index error code's text, else a generic one (never the raw code). */
export const failedIndexReasonText = (reason: string | null | undefined): string =>
  mapIndexRelatedErrorMessage({ message: reason ?? "" }) ??
  tStatic(DATA_GATEWAY_SCHEMA_MODULE, "IMPORT_SCHEMA_MODAL.FAILED_INDEX_UNKNOWN");
