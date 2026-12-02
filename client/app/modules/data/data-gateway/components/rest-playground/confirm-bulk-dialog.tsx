"use client";

import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { BATCH_PATH } from "@/modules/data/data-gateway/rest/path-guard";
import type { RestRequest } from "@/modules/data/data-gateway/rest/rest-client";
import { routedSegments } from "@/modules/data/data-gateway/rest/route-segments";

export type ConfirmKind = "bulk-update" | "bulk-delete" | "bulk-hard-delete" | "hard-delete";

/**
 * The bulk kind a decoded, lower-cased first segment names. Every part after a colon is read, so a path holding a
 * bulk verb anywhere asks (the guard admits only one colon anyway); a segment that does not decode counts as a delete.
 */
function bulkKind(first: string | null | undefined): "bulk-update" | "bulk-delete" | null {
  if (first === undefined) return null;
  if (first === null) return "bulk-delete";
  const verbs = first.split(":").slice(1);
  if (verbs.includes("deletemany")) return "bulk-delete";
  if (verbs.includes("updatemany")) return "bulk-update";
  return null;
}

/**
 * Whether a `hardDelete` value may delete for good. It fails closed (R-V2-15): the server's bool parse also trims `\0`
 * and whitespace a JS `trim()` keeps (U+0085 and others), so any non-blank value other than `false` counts as hard.
 */
function isHardDeleteValue(value: string): boolean {
  const text = value.trim().toLowerCase();
  return text !== "" && text !== "false";
}

type BulkKind = "bulk-update" | "bulk-delete" | "bulk-hard-delete";

const BULK_STRENGTH: Record<BulkKind, number> = { "bulk-update": 1, "bulk-delete": 2, "bulk-hard-delete": 3 };

const stronger = (a: BulkKind | null, b: BulkKind | null): BulkKind | null => {
  if (a === null) return b;
  if (b === null) return a;
  return BULK_STRENGTH[b] > BULK_STRENGTH[a] ? b : a;
};

const isObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/** The kind one batch operation asks for; `undefined` when the operation can't be read. */
function batchOperationKind(operation: unknown): BulkKind | null | undefined {
  if (!isObject(operation) || typeof operation.op !== "string") return undefined;
  const op = operation.op.toLowerCase();
  if (op === "update") return "bulk-update";
  if (op !== "delete") return null;
  // Fails closed: anything but an absent or false hardDelete counts as hard (the server refuses non-booleans anyway).
  const soft = operation.hardDelete === undefined || operation.hardDelete === false;
  return soft ? "bulk-delete" : "bulk-hard-delete";
}

/**
 * The strongest kind any operation of a batch body asks for: an update → bulk update, a delete → bulk delete, a
 * delete with hardDelete → bulk hard delete. It fails closed: a body that can't be read asks as a bulk delete.
 */
function batchKind(body: string | undefined): BulkKind | null {
  if (body === undefined) return null;
  let parsed: unknown;
  try {
    parsed = JSON.parse(body);
  } catch {
    return "bulk-delete";
  }
  if (!isObject(parsed) || !Array.isArray(parsed.operations)) return "bulk-delete";
  let kind: BulkKind | null = null;
  for (const operation of parsed.operations) {
    const own = batchOperationKind(operation);
    kind = stronger(kind, own === undefined ? "bulk-delete" : own);
  }
  return kind;
}

/** Whether a request is a batch, `POST :batch`; its confirmation names the batch. */
export const isBatchRequest = (req: Pick<RestRequest, "method" | "path">): boolean =>
  req.method === "POST" && req.path === BATCH_PATH;

/**
 * Requests that change many records, or delete for good, are confirmed before they are sent (spec §4.2, routes-v2 §5).
 * It fails closed: the verb of `POST /{entity}:{verb}` is compared after decoding and in any case (`routedSegments`),
 * so `/E:DELETEMANY` and `/E%3AdeleteMany` still ask though the server refuses the first. `parseGatewayRoute` stays
 * exact; it only drives hints and routing.
 */
export function needsConfirm(req: RestRequest): ConfirmKind | null {
  const hardDelete = req.query.some(
    ([key, value]) => key.toLowerCase() === "harddelete" && isHardDeleteValue(value),
  );
  if (req.method === "DELETE") return hardDelete ? "hard-delete" : null;
  if (req.method !== "POST") return null;
  if (isBatchRequest(req)) return batchKind(req.body);

  const kind = bulkKind(routedSegments(req.path)[0]);
  return kind === "bulk-delete" && hardDelete ? "bulk-hard-delete" : kind;
}

const COPY: Record<ConfirmKind, { title: string; description: string; action: string }> = {
  "bulk-update": {
    title: "REST_PLAYGROUND.CONFIRM_BULK_UPDATE_TITLE",
    description: "REST_PLAYGROUND.CONFIRM_BULK_DESCRIPTION",
    action: "REST_PLAYGROUND.CONFIRM_UPDATE_RECORDS",
  },
  "bulk-delete": {
    title: "REST_PLAYGROUND.CONFIRM_BULK_DELETE_TITLE",
    description: "REST_PLAYGROUND.CONFIRM_BULK_DESCRIPTION",
    action: "REST_PLAYGROUND.CONFIRM_DELETE_RECORDS",
  },
  "bulk-hard-delete": {
    title: "REST_PLAYGROUND.CONFIRM_BULK_HARD_DELETE_TITLE",
    description: "REST_PLAYGROUND.CONFIRM_BULK_HARD_DELETE_DESCRIPTION",
    action: "REST_PLAYGROUND.CONFIRM_DELETE_PERMANENTLY",
  },
  "hard-delete": {
    title: "REST_PLAYGROUND.CONFIRM_HARD_DELETE_TITLE",
    description: "REST_PLAYGROUND.CONFIRM_HARD_DELETE_DESCRIPTION",
    action: "REST_PLAYGROUND.CONFIRM_DELETE_PERMANENTLY",
  },
};

const BATCH_DESCRIPTION = "REST_PLAYGROUND.CONFIRM_BATCH_DESCRIPTION";

type ConfirmBulkDialogProps = {
  kind: ConfirmKind | null;
  /** The request is a batch: the description names the batch instead of a single filter. */
  batch?: boolean;
  onCancel: () => void;
  onConfirm: () => void;
};

export function ConfirmBulkDialog({ kind, batch = false, onCancel, onConfirm }: Readonly<ConfirmBulkDialogProps>) {
  const { t } = useT("data.gateway.schema");
  const copy = kind ? { ...COPY[kind], ...(batch && { description: BATCH_DESCRIPTION }) } : null;

  return (
    <Dialog open={copy !== null} onOpenChange={(open) => !open && onCancel()}>
      {copy && (
        <DialogContent className="max-w-md rounded-sm border border-border/40">
          <DialogHeader>
            <DialogTitle className="text-left text-sm font-semibold text-foreground">
              {t(copy.title)}
            </DialogTitle>
            <DialogDescription className="text-left text-sm text-muted-foreground">
              {t(copy.description)}
            </DialogDescription>
          </DialogHeader>
          <DialogFooter className="gap-2">
            <Button
              variant="outline"
              size="sm"
              className="text-muted-foreground hover:text-foreground"
              onClick={onCancel}
            >
              {t("REST_PLAYGROUND.CANCEL")}
            </Button>
            <Button variant="destructive" size="sm" onClick={onConfirm}>
              {t(copy.action)}
            </Button>
          </DialogFooter>
        </DialogContent>
      )}
    </Dialog>
  );
}
