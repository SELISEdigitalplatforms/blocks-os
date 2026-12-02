import { useT } from "@seliseblocks/genesis-os";
import { Lock } from "lucide-react";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { KeyValueTable } from "@/modules/logic/function-app/pages/playground-page/parts/key-value-table";
import type { IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IHeadersTabProps {
  draft: IRequestDraft;
  onChange: (patch: Partial<IRequestDraft>) => void;
}

/** Locked headers (added for every call) and the headers the user adds. */
export const HeadersTab = ({ draft, onChange }: Readonly<IHeadersTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const locked = [
    { name: "x-blocks-key", value: t("PG.ADDED_FOR_YOU") },
    ...(draft.authMode === "bearer" ? [{ name: "Authorization", value: t("PG.FROM_AUTH_TAB") }] : []),
    ...(draft.authMode === "cookie" ? [{ name: "Cookie", value: t("PG.FROM_BROWSER") }] : []),
  ];
  return (
    <div className="flex flex-col gap-3">
      <ul className="flex flex-col text-xs" aria-label={t("PG.LOCKED_HEADERS")}>
        {locked.map((row) => (
          <li key={row.name} className="flex items-center gap-3 border-b py-1.5">
            <Lock className="h-3.5 w-3.5 text-low-emphasis" aria-hidden="true" />
            <span className="w-40 font-mono">{row.name}</span>
            <span className="text-medium-emphasis">{row.value}</span>
          </li>
        ))}
      </ul>
      <KeyValueTable label={t("PG.HEADERS")} rows={draft.headers} onChange={(headers) => onChange({ headers })} />
      <p className="text-xs text-medium-emphasis">{t("PG.LOCKED_HINT")}</p>
    </div>
  );
};
