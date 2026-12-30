import { useT } from "@seliseblocks/genesis-os";
import { Plus, X } from "lucide-react";
import { cn } from "@/lib/utils";
import { CELL } from "@/modules/logic/function-app/pages/playground-page/parts/cell";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { VariableArea } from "@/modules/logic/function-app/utils/playground/build-call";
import { localId } from "@/modules/logic/function-app/utils/playground/model";
import { variableNameError, type IPlaygroundVariable } from "@/modules/logic/function-app/utils/playground/variables";

interface IVariablesTabProps {
  variables: IPlaygroundVariable[];
  onChange: (variables: IPlaygroundVariable[]) => void;
  /** `{{names}}` used by this request that have no value. */
  missing: string[];
  /** Where this request uses each `{{name}}`. */
  usage: ReadonlyMap<string, VariableArea[]>;
}

/** My variables (`{{name}}`): one value each. They stay in this browser, for me only. */
export const VariablesTab = ({ variables, onChange, missing, usage }: Readonly<IVariablesTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const change = (id: string, patch: Partial<IPlaygroundVariable>) => onChange(variables.map((item) => (item.id === id ? { ...item, ...patch } : item)));
  const add = (name = "") => onChange([...variables, { id: localId("v"), name, value: "" }]);
  return (
    <div className="flex flex-col gap-2">
      <p className="text-xs text-medium-emphasis">{t("PG.VARIABLES_HINT", { example: "{{name}}" })}</p>
      <p className="text-xs font-medium">
        {t("PG.VARIABLES_COUNT", { count: variables.length })}
        {missing.length > 0 && <span className="ml-2 text-warning-800">{t("PG.VARIABLES_UNRESOLVED", { count: missing.length })}</span>}
      </p>
      <table className="w-full table-fixed text-xs" aria-label={t("PG.VARIABLES")}>
        <thead>
          <tr className="text-left text-medium-emphasis">
            <th className="pb-1 font-medium">{t("PG.NAME")}</th>
            <th className="pb-1 font-medium">{t("PG.VALUE")}</th>
            <th className="w-8 pb-1" aria-label={t("PG.REMOVE")} />
          </tr>
        </thead>
        <tbody>
          {variables.map((item) => {
            const error = variableNameError(item, variables);
            const where = usage.get(item.name);
            return (
              <tr key={item.id} className="border-t align-top">
                <td className="py-1 pr-2">
                  <input
                    aria-label={t("PG.NAME")}
                    aria-invalid={error !== null}
                    className={cn(CELL, error && "border-error")}
                    placeholder={t("PG.VARIABLE_NAME_PLACEHOLDER")}
                    value={item.name}
                    onChange={(event) => change(item.id, { name: event.target.value })}
                  />
                  {error && (
                    <p role="alert" className="mt-0.5 text-[11px] text-error">
                      {t(error === "invalid" ? "PG.VARIABLE_NAME_INVALID" : "PG.VARIABLE_NAME_TAKEN")}
                    </p>
                  )}
                  {where && <p className="mt-0.5 text-[11px] text-medium-emphasis">{t("PG.VARIABLE_USED_IN", { places: where.map((area) => t(`PG.VARIABLE_AREA_${area.toUpperCase()}`)).join(", ") })}</p>}
                </td>
                <td className="py-1 pr-2">
                  <input aria-label={t("PG.VALUE")} className={CELL} placeholder={t("PG.VARIABLE_VALUE_PLACEHOLDER")} value={item.value} onChange={(event) => change(item.id, { value: event.target.value })} />
                </td>
                <td className="py-1">
                  <button type="button" className="rounded-sm p-1 text-medium-emphasis hover:text-error" aria-label={t("PG.REMOVE_ROW", { name: item.name })} onClick={() => onChange(variables.filter((row) => row.id !== item.id))}>
                    <X className="h-3.5 w-3.5" />
                  </button>
                </td>
              </tr>
            );
          })}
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
    </div>
  );
};
