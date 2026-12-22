import { useId, useState, type ReactNode } from "react";
import { CalendarIcon, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { Calendar } from "@/components/ui-kits/calendar/calendar";
import { Label } from "@/components/ui-kits/label/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/modules/localization/components/shared/popover/popover";
import { formatUiDate, type UiDateFormat } from "@/lib/ui-locale";
import type { ExportOutputType } from "@/modules/localization/models/language";

const MODULE = "localization.tools";

/** The formats offered, XLF after CSV (spec #416 §4). JSON is the default (D6). */
export const EXPORT_FORMATS: readonly { id: ExportOutputType; label: string }[] = [
  { id: 0, label: "JSON" },
  { id: 3, label: "XLSX" },
  { id: 4, label: "CSV" },
  { id: 5, label: "XLF" },
];

/** The XLF output type, which has a helper line while it is selected. */
export const XLF_OUTPUT_TYPE: ExportOutputType = 5;

export type ExportDateRange = { from?: Date; to?: Date } | null;

/** A range day: English keeps the browser-locale `toLocaleDateString()` output; other languages use their own. */
const RANGE_DAY: UiDateFormat = {
  englishLocale: undefined,
  intl: { year: "numeric", month: "numeric", day: "numeric" },
};

/** The chosen range as "from - to" (or just "from"), or undefined when no start day is set. */
const formatDateRange = (dateRange: ExportDateRange): string | undefined => {
  if (!dateRange?.from) return undefined;
  const from = formatUiDate(dateRange.from, RANGE_DAY);
  return dateRange.to ? `${from} - ${formatUiDate(dateRange.to, RANGE_DAY)}` : from;
};

export interface ExportFileStepProps {
  outputType: ExportOutputType;
  onOutputTypeChange: (outputType: ExportOutputType) => void;
  dateRange: ExportDateRange;
  onDateRangeChange: (range: ExportDateRange) => void;
  /** The server's or the request's error, shown in place with the choices kept. */
  error: ReactNode | null;
}

/** Step 3: the file format and an optional "only keys updated between" date range. */
export function ExportFileStep({
  outputType,
  onOutputTypeChange,
  dateRange,
  onDateRangeChange,
  error,
}: Readonly<ExportFileStepProps>) {
  const { t } = useT(MODULE);
  const [popoverOpen, setPopoverOpen] = useState(false);
  const xlfHelpId = useId();

  return (
    <div className="flex flex-col gap-4">
      <RadioGroup
        value={String(outputType)}
        onValueChange={(value) => onOutputTypeChange(Number(value) as ExportOutputType)}
        className="space-y-2"
        aria-label={t("EXPORT_KEY.FILE_FORMAT")}
        aria-describedby={outputType === XLF_OUTPUT_TYPE ? xlfHelpId : undefined}
      >
        {EXPORT_FORMATS.map((format) => (
          <div key={format.id} className="flex items-center gap-2">
            <RadioGroupItem value={String(format.id)} id={`export-format-${format.id}`} />
            <Label
              htmlFor={`export-format-${format.id}`}
              className="cursor-pointer text-sm text-foreground/80"
            >
              {format.label}
            </Label>
          </div>
        ))}
      </RadioGroup>
      {outputType === XLF_OUTPUT_TYPE && (
        <p
          id={xlfHelpId}
          className="-mt-2 text-xs text-muted-foreground"
          data-testid="export-xlf-help"
        >
          {t("EXPORT_KEY.XLF_HELP")}
        </p>
      )}

      <div className="flex flex-col gap-1.5">
        <Label id="export-date-range-label" className="text-sm text-foreground/80">
          {t("EXPORT_KEY.ONLY_KEYS_UPDATED_BETWEEN")}
        </Label>
        <div className="flex items-center gap-2">
          <Popover open={popoverOpen} onOpenChange={setPopoverOpen} modal>
            <PopoverTrigger asChild>
              <Button
                variant="outline"
                className="flex w-full justify-between"
                type="button"
                aria-labelledby="export-date-range-label"
              >
                <span className={dateRange?.from ? "font-normal" : "font-normal text-low-emphasis"}>
                  {formatDateRange(dateRange) ?? t("EXPORT_KEY.SET_DATE_RANGE")}
                </span>
                <CalendarIcon className="ml-2 h-4 w-4" aria-hidden="true" />
              </Button>
            </PopoverTrigger>
            <PopoverContent
              className="z-60 w-(--radix-popover-trigger-width) min-w-0 p-0"
              align="start"
            >
              <Calendar
                initialFocus
                className="w-full p-3"
                classNames={{
                  months: "w-full",
                  month: "w-full space-y-4",
                  head_row: "grid grid-cols-7",
                  head_cell:
                    "w-auto rounded-md text-center text-[0.8rem] font-normal text-muted-foreground",
                  row: "mt-2 grid w-full grid-cols-7",
                  cell: "relative flex h-9 items-center justify-center p-0 text-center text-sm focus-within:relative focus-within:z-20 [&:has([aria-selected].day-range-end)]:rounded-r-md [&:has([aria-selected].day-outside)]:bg-accent/50 has-aria-[selected]:bg-accent first:has-aria-[selected]:rounded-l-md last:has-aria-[selected]:rounded-r-md",
                }}
                mode="range"
                defaultMonth={dateRange?.from}
                selected={dateRange?.from ? { from: dateRange.from, to: dateRange.to } : undefined}
                onSelect={(range: ExportDateRange | undefined) => onDateRangeChange(range ?? null)}
                numberOfMonths={1}
                disabled={{ after: new Date() }}
                toDate={new Date()}
              />
              <div className="flex items-center gap-4 px-3 pb-4">
                <Button
                  type="button"
                  variant="outline"
                  className="w-full"
                  onClick={() => {
                    onDateRangeChange(null);
                    setPopoverOpen(false);
                  }}
                >
                  {t("common:RESET")}
                </Button>
                <Button type="button" className="w-full" onClick={() => setPopoverOpen(false)}>
                  {t("common:APPLY")}
                </Button>
              </div>
            </PopoverContent>
          </Popover>
          {dateRange?.from && (
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="h-9 w-9 shrink-0"
              aria-label={t("EXPORT_KEY.CLEAR_DATE_RANGE")}
              onClick={() => onDateRangeChange(null)}
            >
              <X className="h-4 w-4" aria-hidden="true" />
            </Button>
          )}
        </div>
        <p className="text-xs text-muted-foreground">{t("EXPORT_KEY.DATE_RANGE_HINT")}</p>
      </div>

      {error && (
        <div
          role="alert"
          className="rounded-sm border border-error/40 bg-error/5 p-2 text-xs text-error"
        >
          {error}
        </div>
      )}
    </div>
  );
}
