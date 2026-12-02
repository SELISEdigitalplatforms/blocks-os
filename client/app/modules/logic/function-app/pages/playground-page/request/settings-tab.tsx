import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { TIMEOUT_CHOICES_MS, type IRequestSettings } from "@/modules/logic/function-app/utils/playground/model";

/** Stop waiting after N seconds; follow redirects or show them. */
export const SettingsTab = ({ settings, onChange }: Readonly<{ settings: IRequestSettings; onChange: (settings: IRequestSettings) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex max-w-sm flex-col gap-3">
      <div className="flex flex-col gap-1.5">
        <span className="text-sm font-medium">{t("PG.STOP_WAITING")}</span>
        <Select value={String(settings.timeoutMs)} onValueChange={(value) => onChange({ ...settings, timeoutMs: Number(value) })}>
          <SelectTrigger aria-label={t("PG.STOP_WAITING")}>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {TIMEOUT_CHOICES_MS.map((ms) => (
              <SelectItem key={ms} value={String(ms)}>
                {t("PG.SECONDS", { count: ms / 1000 })}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>
      <label className="flex items-center gap-2 text-sm" htmlFor="pg-follow-redirects">
        <Checkbox id="pg-follow-redirects" checked={settings.followRedirects} onCheckedChange={(value) => onChange({ ...settings, followRedirects: value === true })} />
        <span>{t("PG.FOLLOW_REDIRECTS")}</span>
      </label>
    </div>
  );
};
