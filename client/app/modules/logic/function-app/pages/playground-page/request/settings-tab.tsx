import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IRequestSettings } from "@/modules/logic/function-app/utils/playground/model";

/** Follow redirects or show them. */
export const SettingsTab = ({ settings, onChange }: Readonly<{ settings: IRequestSettings; onChange: (settings: IRequestSettings) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex max-w-sm flex-col gap-3">
      <label className="flex items-center gap-2 text-sm" htmlFor="pg-follow-redirects">
        <Checkbox id="pg-follow-redirects" checked={settings.followRedirects} onCheckedChange={(value) => onChange({ ...settings, followRedirects: value === true })} />
        <span>{t("PG.FOLLOW_REDIRECTS")}</span>
      </label>
    </div>
  );
};
