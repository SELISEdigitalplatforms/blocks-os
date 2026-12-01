import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import type {
  IAlertRecipient,
  IAlertRecipientMonitor,
} from "@/modules/monitor/models/alert-recipients.model";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

const MONITOR_ALERT_RECIPIENTS_MODULE = "monitor.alert-recipients";

/** Chips shown per row before "+K more" (#256 Q6). */
export const MAX_VISIBLE_CHIPS = 5;

type MonitorChipsProps = {
  names: string[];
};

const MonitorChips = ({ names }: MonitorChipsProps) => {
  const { t } = useT(MONITOR_ALERT_RECIPIENTS_MODULE);
  const [expanded, setExpanded] = useState(false);
  const hidden = names.length - MAX_VISIBLE_CHIPS;
  const visible = expanded || hidden <= 0 ? names : names.slice(0, MAX_VISIBLE_CHIPS);
  return (
    <>
      {visible.map((name, index) => (
        <Badge
          // Names are not unique, so the position keeps the key stable.
          key={`${name}-${index}`} //nosonar
          variant="secondary"
          className="inline-flex rounded-full px-2.5 font-normal"
        >
          {name}
        </Badge>
      ))}
      {hidden > 0 && (
        // Stays in place as "Show less" once expanded, so keyboard focus is never dropped.
        <Button
          type="button"
          variant="link"
          size="sm"
          className="h-7 px-1"
          aria-expanded={expanded}
          onClick={() => setExpanded((value) => !value)}
        >
          {expanded
            ? t("RECIPIENTS_TABLE.SHOW_LESS")
            : t("RECIPIENTS_TABLE.MORE", { count: hidden })}
        </Button>
      )}
    </>
  );
};

type RecipientRowProps = {
  recipient: IAlertRecipient;
  monitorsById: ReadonlyMap<string, IAlertRecipientMonitor>;
  totalMonitors: number;
  isRemoving: boolean;
  onEdit: (recipient: IAlertRecipient) => void;
  onRemove: (recipient: IAlertRecipient) => void;
};

const RecipientRow = ({
  recipient,
  monitorsById,
  totalMonitors,
  isRemoving,
  onEdit,
  onRemove,
}: RecipientRowProps) => {
  const { t } = useT(MONITOR_ALERT_RECIPIENTS_MODULE);
  const names = recipient.monitorIds
    .map((id) => monitorsById.get(id)?.name)
    .filter((name): name is string => !!name)
    .sort((a, b) => a.localeCompare(b, undefined, { sensitivity: "base" }));

  return (
    <TableRow className="border-border hover:bg-primary/[0.04]">
      <TableCell className="py-3 pl-[18px] md:pl-[18px]">
        <div className="flex min-w-0 items-center gap-3">
          <span
            aria-hidden="true"
            className="flex h-8 w-8 shrink-0 items-center justify-center rounded-lg bg-surface-warm text-[13px] font-semibold text-muted-foreground"
          >
            {recipient.email.charAt(0).toUpperCase()}
          </span>
          <span className="break-all text-[13px] font-medium text-high-emphasis">
            {recipient.email}
          </span>
        </div>
      </TableCell>
      <TableCell className="py-3">
        <div className="flex flex-wrap items-center gap-1.5">
          {recipient.allMonitors ? (
            <>
              <Badge className="inline-flex rounded-full px-3">
                {t("RECIPIENTS_TABLE.ALL_MONITORS", { total: totalMonitors })}
              </Badge>
              <span className="text-[13px] text-muted-foreground">
                {t("RECIPIENTS_TABLE.NEW_MONITORS_TOO")}
              </span>
            </>
          ) : (
            <>
              <span className="mr-1 text-[13px] font-semibold text-foreground">
                {names.length === 0
                  ? t("RECIPIENTS_TABLE.NO_MONITORS")
                  : t("RECIPIENTS_TABLE.MONITORS_LABEL", { count: names.length })}
              </span>
              <MonitorChips names={names} />
            </>
          )}
        </div>
      </TableCell>
      <TableCell className="py-3 pr-4 md:pr-4">
        <div className="flex justify-end gap-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            aria-label={t("RECIPIENTS_TABLE.EDIT_ARIA", { email: recipient.email })}
            onClick={() => onEdit(recipient)}
          >
            {t("common:EDIT")}
          </Button>
          {/* blocks-error-800 meets AA in both themes (about 9.7:1 light, 11.3:1 dark); --destructive does not. */}
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="text-blocks-error-800 hover:text-blocks-error-800"
            aria-label={t("RECIPIENTS_TABLE.REMOVE_ARIA", { email: recipient.email })}
            disabled={isRemoving}
            onClick={() => onRemove(recipient)}
          >
            {isRemoving && <Loader2 aria-hidden="true" className="mr-1 h-4 w-4 animate-spin" />}
            {t("common:REMOVE")}
          </Button>
        </div>
      </TableCell>
    </TableRow>
  );
};

type RecipientsTableProps = {
  recipients: IAlertRecipient[];
  monitorsById: ReadonlyMap<string, IAlertRecipientMonitor>;
  totalMonitors: number;
  /** The email being removed, if any. */
  removingEmail: string | null;
  onEdit: (recipient: IAlertRecipient) => void;
  onRemove: (recipient: IAlertRecipient) => void;
};

/**
 * Recipient | Gets alerts for | Actions. The table keeps a 760 px minimum width and scrolls inside
 * its card on narrow screens, so the page itself never scrolls sideways.
 */
const RecipientsTable = ({
  recipients,
  monitorsById,
  totalMonitors,
  removingEmail,
  onEdit,
  onRemove,
}: RecipientsTableProps) => {
  const { t } = useT(MONITOR_ALERT_RECIPIENTS_MODULE);
  return (
    <Table className="min-w-[760px]">
      <TableHeader>
        <TableRow className="border-border hover:bg-transparent">
          <TableHead className="w-[30%] pl-[18px] h-[38px] px-2.5 text-xs font-medium text-muted-foreground md:px-2.5 md:pl-[18px]">
            {t("RECIPIENTS_TABLE.COLUMN_RECIPIENT")}
          </TableHead>
          <TableHead className="h-[38px] px-2.5 text-xs font-medium text-muted-foreground md:px-2.5">
            {t("RECIPIENTS_TABLE.COLUMN_GETS_ALERTS_FOR")}
          </TableHead>
          <TableHead className="w-[180px] pr-4 text-right h-[38px] px-2.5 text-xs font-medium text-muted-foreground md:px-2.5 md:pr-4">
            {t("common:ACTIONS")}
          </TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {recipients.map((recipient) => (
          <RecipientRow
            key={recipient.email}
            recipient={recipient}
            monitorsById={monitorsById}
            totalMonitors={totalMonitors}
            isRemoving={removingEmail === recipient.email}
            onEdit={onEdit}
            onRemove={onRemove}
          />
        ))}
      </TableBody>
    </Table>
  );
};

export default RecipientsTable;
