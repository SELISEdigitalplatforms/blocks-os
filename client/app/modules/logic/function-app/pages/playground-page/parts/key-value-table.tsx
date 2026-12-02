import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Paperclip, X } from "lucide-react";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { emptyRow, rowsToText, textToRows, type IKeyValue } from "@/modules/logic/function-app/utils/playground/model";

interface IKeyValueTableProps {
  rows: IKeyValue[];
  onChange: (rows: IKeyValue[]) => void;
  /** Label of the table, read by screen readers ("Query params", "Headers"). */
  label: string;
  /** Form data: each row may carry a file. */
  allowFiles?: boolean;
  /** `:` for headers, `=` for params and fields. */
  separator?: string;
}

const CELL = "h-8 w-full rounded-sm border border-transparent bg-transparent px-2 font-mono text-xs outline-hidden hover:border-border focus:border-primary";

/** Rows with an on/off box, name and value; typing in the last row adds a new one. Bulk edit shows them as text. */
export const KeyValueTable = ({ rows, onChange, label, allowFiles, separator = ":" }: Readonly<IKeyValueTableProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [bulk, setBulk] = useState<string | null>(null);
  const [lastId, setLastId] = useState(() => emptyRow().id);
  const shown = [...rows, { ...emptyRow(), id: lastId }];

  const change = (id: string, patch: Partial<IKeyValue>) => {
    if (id === lastId) {
      onChange([...rows, { ...emptyRow(), id, ...patch }]);
      setLastId(emptyRow().id);
      return;
    }
    onChange(rows.map((row) => (row.id === id ? { ...row, ...patch } : row)));
  };

  if (bulk !== null) {
    return (
      <div className="flex flex-col gap-2">
        <Textarea aria-label={t("PG.BULK_EDIT")} className="min-h-[140px] font-mono text-xs" value={bulk} onChange={(event) => setBulk(event.target.value)} />
        <p className="text-xs text-medium-emphasis">{t("PG.BULK_HINT", { separator })}</p>
        <div>
          <button
            type="button"
            className="text-xs font-semibold text-primary hover:underline"
            onClick={() => {
              onChange(textToRows(bulk, separator));
              setBulk(null);
            }}
          >
            {t("PG.KEY_VALUE_EDIT")}
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-1">
      <table className="w-full table-fixed text-xs" aria-label={label}>
        <thead>
          <tr className="text-left text-medium-emphasis">
            <th className="w-8 pb-1 font-medium" aria-label={t("PG.ON")} />
            <th className="pb-1 font-medium">{t("PG.NAME")}</th>
            <th className="pb-1 font-medium">{t("PG.VALUE")}</th>
            <th className="w-8 pb-1" aria-label={t("PG.REMOVE")} />
          </tr>
        </thead>
        <tbody>
          {shown.map((row) => (
            <tr key={row.id} className="border-t">
              <td className="py-1">
                {row.id !== lastId && <Checkbox aria-label={t("PG.TURN_ON", { name: row.name })} checked={row.enabled} onCheckedChange={(value) => change(row.id, { enabled: value === true })} />}
              </td>
              <td className="py-1 pr-2">
                <input aria-label={t("PG.NAME")} className={CELL} placeholder={t("PG.ADD_NAME")} value={row.name} onChange={(event) => change(row.id, { name: event.target.value })} />
              </td>
              <td className="py-1 pr-2">
                <div className="flex items-center gap-1">
                  {row.file ? (
                    <span className="truncate px-2 font-mono text-xs">{row.file.name}</span>
                  ) : (
                    <input aria-label={t("PG.VALUE")} className={CELL} placeholder={t("PG.VALUE")} value={row.value} onChange={(event) => change(row.id, { value: event.target.value })} />
                  )}
                  {allowFiles && (
                    <label className="cursor-pointer rounded-sm p-1 text-medium-emphasis hover:text-primary" title={t("PG.PICK_FILE")}>
                      <Paperclip className="h-3.5 w-3.5" aria-hidden="true" />
                      <span className="sr-only">{t("PG.PICK_FILE")}</span>
                      <input type="file" className="sr-only" onChange={(event) => change(row.id, { file: event.target.files?.[0] ?? null, value: "" })} />
                    </label>
                  )}
                </div>
              </td>
              <td className="py-1">
                {row.id !== lastId && (
                  <button type="button" className="rounded-sm p-1 text-medium-emphasis hover:text-error" aria-label={t("PG.REMOVE_ROW", { name: row.name })} onClick={() => onChange(rows.filter((item) => item.id !== row.id))}>
                    <X className="h-3.5 w-3.5" />
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {!allowFiles && (
        <div>
          <button type="button" className="text-xs font-semibold text-primary hover:underline" onClick={() => setBulk(rowsToText(rows, separator))}>
            {t("PG.BULK_EDIT")}
          </button>
        </div>
      )}
    </div>
  );
};
