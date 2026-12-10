import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { KeyValueTable } from "@/modules/logic/function-app/pages/playground-page/parts/key-value-table";
import { routeParamList, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IParamsTabProps {
  draft: IRequestDraft;
  onChange: (patch: Partial<IRequestDraft>) => void;
}

/** Path params (found from `:name` in the address) and query params. */
export const ParamsTab = ({ draft, onChange }: Readonly<IParamsTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const params = routeParamList(draft.path);
  return (
    <div className="flex flex-col gap-4">
      {params.length > 0 && (
        <div className="flex flex-col gap-1">
          <span className="text-xs font-semibold">{t("PG.PATH_PARAMS")}</span>
          <table className="w-full table-fixed text-xs" aria-label={t("PG.PATH_PARAMS")}>
            <tbody>
              {params.map(({ name, optional }) => (
                <tr key={name} className="border-t">
                  <td className="w-40 py-1 font-mono">{name}</td>
                  <td className="py-1 pr-2">
                    <input
                      aria-label={t("PG.PATH_VALUE", { name })}
                      className="h-8 w-full rounded-sm border bg-background px-2 font-mono text-xs outline-hidden focus:border-primary"
                      value={draft.pathValues[name] ?? ""}
                      placeholder={optional ? t("PG.PATH_OPTIONAL") : undefined}
                      onChange={(event) => onChange({ pathValues: { ...draft.pathValues, [name]: event.target.value } })}
                    />
                  </td>
                  <td className="w-48 py-1 text-medium-emphasis">{t("PG.FROM_ADDRESS", { name })}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <div className="flex flex-col gap-1">
        <span className="text-xs font-semibold">{t("PG.QUERY_PARAMS")}</span>
        <KeyValueTable label={t("PG.QUERY_PARAMS")} rows={draft.params} separator="=" onChange={(params) => onChange({ params })} />
      </div>
    </div>
  );
};
