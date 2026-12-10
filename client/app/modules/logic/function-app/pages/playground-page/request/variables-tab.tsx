import { useT } from "@seliseblocks/genesis-os";
import { Plus, X } from "lucide-react";
import { cn } from "@/lib/utils";
import { CELL } from "@/modules/logic/function-app/pages/playground-page/parts/cell";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { localId } from "@/modules/logic/function-app/utils/playground/model";
import { VARIABLE_NAME, type IPlaygroundVariable } from "@/modules/logic/function-app/utils/playground/variables";

interface IVariablesTabProps {
  variables: IPlaygroundVariable[];
  onChange: (variables: IPlaygroundVariable[]) => void;
  /** `{{names}}` used by this request that have no value. */
  missing: string[];
}

/** My variables (`{{name}}`): a starting value and the value in use. They stay in this browser, for me only. */
export const VariablesTab = ({ variables, onChange, missing }: Readonly<IVariablesTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const change = (id: string, patch: Partial<IPlaygroundVariable>) => onChange(variables.map((item) => (item.id === id ? { ...item, ...patch } : item)));
  const add = (name = "") => onChange([...variables, { id: localId("v"), name, initial: "", current: "" }]);
  return (
    <div className="flex flex-col gap-2">
      <table className="w-full table-fixed text-xs" aria-label={t("PG.VARIABLES")}>
        <thead>
          <tr className="text-left text-medium-emphasis">
            <th className="pb-1 font-medium">{t("PG.NAME")}</th>
            <th className="pb-1 font-medium">{t("PG.STARTING_VALUE")}</th>
            <th className="pb-1 font-medium">{t("PG.CURRENT_VALUE")}</th>
            <th className="w-8 pb-1" aria-label={t("PG.REMOVE")} />
          </tr>
        </thead>
        <tbody>
          {variables.map((item) => (
            <tr key={item.id} className="border-t">
              <td className="py-1 pr-2">
                <input
                  aria-label={t("PG.NAME")}
                  aria-invalid={item.name !== "" && !VARIABLE_NAME.test(item.name)}
                  className={cn(CELL, item.name !== "" && !VARIABLE_NAME.test(item.name) && "border-error")}
                  value={item.name}
                  onChange={(event) => change(item.id, { name: event.target.value })}
                />
              </td>
              <td className="py-1 pr-2">
                <input aria-label={t("PG.STARTING_VALUE")} className={CELL} placeholder={t("PG.STARTING_VALUE_PLACEHOLDER")} value={item.initial} onChange={(event) => change(item.id, { initial: event.target.value })} />
              </td>
              <td className="py-1 pr-2">
                <input aria-label={t("PG.CURRENT_VALUE")} className={CELL} value={item.current} placeholder={item.initial || t("PG.CURRENT_VALUE_PLACEHOLDER")} onChange={(event) => change(item.id, { current: event.target.value })} />
              </td>
              <td className="py-1">
                <button type="button" className="rounded-sm p-1 text-medium-emphasis hover:text-error" aria-label={t("PG.REMOVE_ROW", { name: item.name })} onClick={() => onChange(variables.filter((row) => row.id !== item.id))}>
                  <X className="h-3.5 w-3.5" />
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className="flex items-center gap-1 text-xs font-semibold text-primary hover:underline" onClick={() => add()}>
          <Plus className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.ADD_VARIABLE")}</span>
        </button>
        {missing.map((name) => (
          <button key={name} type="button" className="shrink-0 whitespace-nowrap rounded-sm border border-warning-300 px-1.5 py-0.5 font-mono text-[11px] text-warning-800" onClick={() => add(name)}>
            {t("PG.ADD_MISSING", { name })}
          </button>
        ))}
      </div>
      <p className="text-xs text-medium-emphasis">{t("PG.VARIABLES_HINT", { example: "{{name}}" })}</p>
    </div>
  );
};
