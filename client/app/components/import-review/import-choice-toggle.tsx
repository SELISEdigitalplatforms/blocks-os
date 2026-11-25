import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

export type ImportChoice = "mine" | "incoming";

/** One "use mine / use incoming" switch. */
export const ImportChoiceToggle = ({
  label,
  value,
  onChange,
}: {
  label: string;
  value: ImportChoice;
  onChange: (value: ImportChoice) => void;
}) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <fieldset
      aria-label={t("IMPORT_CHOICE_TOGGLE.USE_FOR", { label })}
      className="m-0 inline-flex min-w-0 rounded-md border p-0"
    >
      {(["mine", "incoming"] as const).map((choice) => (
        <button
          key={choice}
          type="button"
          aria-pressed={value === choice}
          className={cn(
            "px-2.5 py-1 text-xs font-medium first:rounded-l-md last:rounded-r-md",
            "focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
            value === choice
              ? "bg-primary text-primary-foreground"
              : "text-medium-emphasis hover:bg-muted/50",
          )}
          onClick={() => onChange(choice)}
        >
          {choice === "mine" ? t("IMPORT_CHOICE_TOGGLE.MINE") : t("IMPORT_CHOICE_TOGGLE.INCOMING")}
        </button>
      ))}
    </fieldset>
  );
};
