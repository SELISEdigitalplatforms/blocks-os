import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { RANGES, type RangeId } from "@/modules/logic/function-app/utils/dashboard";

export const RANGE_KEYS: Record<RangeId, string> = {
  "1h": "DASHBOARD.RANGE_1H",
  "6h": "DASHBOARD.RANGE_6H",
  "24h": "DASHBOARD.RANGE_24H",
  "7d": "DASHBOARD.RANGE_7D",
  "30d": "DASHBOARD.RANGE_30D",
};

/** 1 h · 6 h · 24 h · 7 d · 30 d: the time range of the numbers and charts (30 d: older days from the daily summary). */
export const RangePicker = ({ value, onChange }: Readonly<{ value: RangeId; onChange: (id: RangeId) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <fieldset className="m-0 flex min-w-0 gap-1 border-0 p-0" aria-label={t("DASHBOARD.RANGE_LABEL")}>
      {RANGES.map((range) => (
        <Button key={range.id} type="button" size="sm" variant={range.id === value ? "default" : "outline"} aria-pressed={range.id === value} onClick={() => onChange(range.id)}>
          {t(RANGE_KEYS[range.id])}
        </Button>
      ))}
    </fieldset>
  );
};
