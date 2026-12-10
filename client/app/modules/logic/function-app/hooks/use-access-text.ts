import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PERMISSION_PREFIX } from "@/modules/logic/function-app/components/project-transfer/transfer-logic";

/** Who can call, in plain words. */
export const useAccessText = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (label: string | null) => {
    if (!label) return t("TRANSFER.ACCESS_SIGNED_IN");
    if (label.startsWith(PERMISSION_PREFIX))
      return t("TRANSFER.ACCESS_PERMISSION", { name: label.slice(PERMISSION_PREFIX.length) });
    if (label === "public") return t("TRANSFER.ACCESS_PUBLIC");
    if (label === "rules") return t("TRANSFER.ACCESS_RULES");
    return t("TRANSFER.ACCESS_SIGNED_IN");
  };
};
