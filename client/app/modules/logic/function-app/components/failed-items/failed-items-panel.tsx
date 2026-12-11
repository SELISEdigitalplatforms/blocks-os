import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import "@/modules/logic/function-app/components/failed-items/failed-items.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeadLetters } from "@/modules/logic/function-app/hooks/use-dead-letters";
import type { DlqItem } from "@/modules/logic/function-app/types/dead-letter.types";
import { formatBytes } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/lib/format";

const FALLBACK_KEEP_DAYS = 7;
const FALLBACK_MAX_ENTRIES = 1000;

interface IItemRowProps {
  item: DlqItem;
  canAct: boolean;
  busy: boolean;
  onReplay: (id: string) => void;
  onRemove: (id: string) => void;
}

const ItemRow = ({ item, canAct, busy, onReplay, onRemove }: Readonly<IItemRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <tr>
      <td title={formatAbsoluteTime(item.failedAt)}>{formatRelativeTime(item.failedAt)}</td>
      <td>{item.functionId || t("FAILED_ITEMS.UNKNOWN_FUNCTION")}</td>
      <td>{item.type}</td>
      <td className="wbx-fail-reason" title={item.error}>
        {item.error}
      </td>
      <td>{item.attempts}</td>
      <td>{formatBytes(item.size)}</td>
      {canAct && (
        <td className="wbx-fail-actions">
          <button
            type="button"
            className="wbx-btn"
            disabled={busy || !item.replayable}
            title={item.replayable ? undefined : t("FAILED_ITEMS.NOT_REPLAYABLE_HINT")}
            onClick={() => onReplay(item.id)}
          >
            {t("FAILED_ITEMS.REPLAY")}
          </button>
          <button type="button" className="wbx-btn" disabled={busy} onClick={() => onRemove(item.id)}>
            {t("FAILED_ITEMS.DELETE")}
          </button>
        </td>
      )}
    </tr>
  );
};

/** FAILED ITEMS tab of the bottom panel: background items that failed for good, newest first, with Replay and Delete. */
export const FailedItemsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const letters = useDeadLetters();
  const [confirmClear, setConfirmClear] = useState(false);
  const { data } = letters;
  const items = data?.items ?? [];
  const canAct = !letters.denied;

  const clearAll = async () => {
    await letters.clear();
    setConfirmClear(false);
  };

  const renderBody = () => {
    if (letters.isLoading) return <p className="wbx-empty">{t("FAILED_ITEMS.LOADING")}</p>;
    if (letters.isError) return <p className="wbx-empty">{t("FAILED_ITEMS.LOAD_FAILED")}</p>;
    if (items.length === 0) return <p className="wbx-empty">{t("FAILED_ITEMS.EMPTY")}</p>;
    return (
      <table className="wbx-fail-table">
        <thead>
          <tr>
            <th>{t("FAILED_ITEMS.COL_TIME")}</th>
            <th>{t("FAILED_ITEMS.COL_FUNCTION")}</th>
            <th>{t("FAILED_ITEMS.COL_TYPE")}</th>
            <th>{t("FAILED_ITEMS.COL_REASON")}</th>
            <th>{t("FAILED_ITEMS.COL_ATTEMPTS")}</th>
            <th>{t("FAILED_ITEMS.COL_SIZE")}</th>
            {canAct && <th>{t("FAILED_ITEMS.COL_ACTIONS")}</th>}
          </tr>
        </thead>
        <tbody>
          {items.map((item) => (
            <ItemRow key={item.id} item={item} canAct={canAct} busy={letters.busy} onReplay={letters.replay} onRemove={letters.remove} />
          ))}
        </tbody>
      </table>
    );
  };

  return (
    <div className="wbx-fail">
      <div className="wbx-toolbar">
        <button type="button" className="wbx-btn" onClick={() => letters.refresh()}>
          {t("FAILED_ITEMS.REFRESH")}
        </button>
        {canAct && (
          <button type="button" className="wbx-btn" disabled={letters.busy || items.length === 0} onClick={() => setConfirmClear(true)}>
            {t("FAILED_ITEMS.CLEAR_ALL")}
          </button>
        )}
      </div>
      <p className="wbx-note">
        {t("FAILED_ITEMS.NOTE", { days: data?.keepDays || FALLBACK_KEEP_DAYS, max: data?.maxEntries || FALLBACK_MAX_ENTRIES })}
      </p>
      {letters.actionError && (
        <p className="wbx-fail-error" role="alert">
          {t(letters.actionError)}
        </p>
      )}
      <div className="wbx-scroll">{renderBody()}</div>
      {(letters.hasPrevious || letters.hasNext) && (
        <div className="wbx-fail-pager">
          <button type="button" className="wbx-btn" disabled={!letters.hasPrevious} onClick={letters.previous}>
            {t("FAILED_ITEMS.PREVIOUS")}
          </button>
          <span>{t("FAILED_ITEMS.PAGE", { page: letters.page })}</span>
          <button type="button" className="wbx-btn" disabled={!letters.hasNext} onClick={letters.next}>
            {t("FAILED_ITEMS.NEXT")}
          </button>
        </div>
      )}
      <ConfirmDialog
        open={confirmClear}
        onOpenChange={setConfirmClear}
        title={t("FAILED_ITEMS.CLEAR_TITLE")}
        description={t("FAILED_ITEMS.CLEAR_TEXT")}
        confirmLabel={t("FAILED_ITEMS.CLEAR_ALL")}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          clearAll().catch(() => undefined);
        }}
        isPending={letters.busy}
        destructive
      />
    </div>
  );
};
