import { Check } from "lucide-react";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

/** Where the user is: 0 choose a file, 1 review the preview, 2 imported. */
export const ImportSteps = ({ current }: { current: 0 | 1 | 2 }) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const steps = [t("IMPORT_STEPS.CHOOSE_FILE"), t("IMPORT_STEPS.REVIEW_CHANGES"), t("common:DONE")];
  return (
    <ol className="flex items-center gap-2 text-xs" aria-label={t("IMPORT_STEPS.IMPORT_STEPS")}>
      {steps.map((label, index) => {
        const done = index < current;
        const active = index === current;
        return (
          <li
            key={label}
            className="flex items-center gap-2"
            aria-current={active ? "step" : undefined}
          >
            <span
              className={cn(
                "flex h-5 w-5 items-center justify-center rounded-full border text-[11px] font-semibold",
                done && "border-primary bg-primary text-primary-foreground",
                active && "border-primary text-primary",
                !done && !active && "border-border text-medium-emphasis",
              )}
            >
              {done ? <Check className="h-3 w-3" aria-hidden="true" /> : index + 1}
            </span>
            <span className={cn(active ? "font-semibold" : "text-medium-emphasis")}>{label}</span>
            {index < steps.length - 1 && <span className="h-px w-6 bg-border" aria-hidden="true" />}
          </li>
        );
      })}
    </ol>
  );
};
