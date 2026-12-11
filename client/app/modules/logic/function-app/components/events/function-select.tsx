import { useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionIds } from "@/modules/logic/function-app/utils/workspace";

/** The function filter of the EVENTS tab (empty = the whole project); the summary and every list follow it. */
export const FunctionSelect = ({ value, onChange }: Readonly<{ value: string; onChange: (functionId: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const functions = useMemo(() => functionIds(workspace), [workspace]);
  return (
    <select aria-label={t("EVENTS.FILTER_FUNCTION")} value={value} onChange={(event) => onChange(event.target.value)}>
      <option value="">{t("EVENTS.ALL_FUNCTIONS")}</option>
      {functions.map((id) => (
        <option key={id} value={id}>
          {id}
        </option>
      ))}
    </select>
  );
};
