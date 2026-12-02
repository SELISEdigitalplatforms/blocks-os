"use client";

import { useT } from "@seliseblocks/genesis-os/i18n";

import { Badge } from "@/components/ui-kits/badge/badge";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  GraphLogBatchOutcome,
  IGraphLogBatch,
  isFailedBatchStatus,
} from "@/modules/data/data-gateway/models/graph-log-history";

/** A batch holds at most 100 operations; more lines than that are never drawn. */
export const MAX_BATCH_LINES = 100;

const OUTCOME_KEYS: Record<GraphLogBatchOutcome, string> = {
  committed: "GRAPH_LOG_BATCH_LINES.OUTCOME_COMMITTED",
  rolled_back: "GRAPH_LOG_BATCH_LINES.OUTCOME_ROLLED_BACK",
  completed: "GRAPH_LOG_BATCH_LINES.OUTCOME_COMPLETED",
  partial: "GRAPH_LOG_BATCH_LINES.OUTCOME_PARTIAL",
  refused: "GRAPH_LOG_BATCH_LINES.OUTCOME_REFUSED",
  unknown: "GRAPH_LOG_BATCH_LINES.OUTCOME_UNKNOWN",
};

const LABEL = "text-xs uppercase tracking-widest text-muted-foreground";

const Field = ({ label, value }: { label: string; value: string }) => (
  <div className="flex flex-col gap-1">
    <span className={LABEL}>{label}</span>
    <span className="break-all text-sm text-foreground">{value}</span>
  </div>
);

const HEADERS = [
  "GRAPH_LOG_BATCH_LINES.INDEX",
  "GRAPH_LOG_BATCH_LINES.ID",
  "GRAPH_LOG_BATCH_LINES.SCHEMA",
  "GRAPH_LOG_BATCH_LINES.OPERATION",
  "GRAPH_LOG_BATCH_LINES.STATUS",
  "GRAPH_LOG_BATCH_LINES.ROWS",
];

/**
 * The batch block of the Graph Log details sheet: the mode, the outcome and a line per operation. Statuses are shown
 * as their word on a badge, never by colour alone; ids and schemas wrap, and the table scrolls sideways on its own.
 */
export const GraphLogBatchLines = ({ batch }: { batch: IGraphLogBatch }) => {
  const { t } = useT("data.gateway.analytics");
  const outcomeKey = OUTCOME_KEYS[batch.outcome];
  const lines = (batch.operations ?? []).slice(0, MAX_BATCH_LINES);

  return (
    <div className="flex min-w-0 flex-col gap-4">
      <div className="grid grid-cols-2 gap-4">
        <Field
          label={t("GRAPH_LOG_BATCH_LINES.MODE")}
          value={t(batch.atomic ? "GRAPH_LOG_BATCH_LINES.MODE_ATOMIC" : "GRAPH_LOG_BATCH_LINES.MODE_NOT_ATOMIC")}
        />
        <Field label={t("GRAPH_LOG_BATCH_LINES.OUTCOME")} value={outcomeKey ? t(outcomeKey) : batch.outcome} />
      </div>

      <div className="max-w-full overflow-x-auto rounded-sm border border-border/40">
        <Table className="text-xs" wrapperClassName="overflow-visible">
          <TableHeader>
            <TableRow>
              {HEADERS.map((key) => (
                <TableHead key={key} className="h-9 text-xs">
                  {t(key)}
                </TableHead>
              ))}
            </TableRow>
          </TableHeader>
          <TableBody>
            {lines.map((line) => (
              <TableRow key={line.index}>
                <TableCell className="tabular-nums">{line.index}</TableCell>
                <TableCell className="break-all">{line.id || "—"}</TableCell>
                <TableCell className="break-all">{line.schema}</TableCell>
                <TableCell>{line.op}</TableCell>
                <TableCell>
                  <Badge variant={isFailedBatchStatus(line.status) ? "error" : "secondary"}>{line.status}</Badge>
                </TableCell>
                <TableCell className="tabular-nums">{line.rowsAffected}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </div>
  );
};
