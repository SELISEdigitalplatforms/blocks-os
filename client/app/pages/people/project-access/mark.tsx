import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import type { Mark } from "./grant-model";
import { I18N_MODULE } from "./access-labels";

interface MarkPillProps {
  mark: Mark;
  /** What the count counts: actions of one menu, or menus of a group. */
  unit?: "actions" | "menus";
  /** The environment, for screen readers ("Full in Production"). */
  label?: string;
  className?: string;
}

/**
 * One mark of the menu list: `–` none, `View`, `4/8`, `Full`. The words are there for screen
 * readers and colour is never the only sign (§4 Accessibility).
 */
export const MarkPill = ({ mark, unit = "actions", label, className }: MarkPillProps) => {
  const { t } = useT(I18N_MODULE);
  let text: string;
  let spoken: string;
  let tone: string;
  switch (mark.kind) {
    case "full":
      text = t("PROJECT_ACCESS.MARK_FULL");
      spoken = t("PROJECT_ACCESS.MARK_FULL_SPOKEN");
      tone = "bg-blocks-primary-700 text-background";
      break;
    case "view":
      text = t("PROJECT_ACCESS.MARK_VIEW");
      spoken = t("PROJECT_ACCESS.MARK_VIEW_SPOKEN");
      tone = "bg-blocks-primary-50 text-blocks-primary-700";
      break;
    case "some":
      text = `${mark.held}/${mark.total}`;
      spoken =
        unit === "menus"
          ? t("PROJECT_ACCESS.MARK_SOME_MENUS_SPOKEN", { count: mark.held, total: mark.total })
          : t("PROJECT_ACCESS.MARK_SOME_ACTIONS_SPOKEN", { count: mark.held, total: mark.total });
      tone = "bg-neutral-200 text-high-emphasis";
      break;
    default:
      text = "–";
      spoken = t("PROJECT_ACCESS.MARK_NONE_SPOKEN");
      tone = "text-low-emphasis";
  }
  return (
    <span
      className={cn(
        "inline-flex h-5 min-w-[2.5rem] items-center justify-center rounded px-1.5 text-xs font-medium",
        tone,
        className,
      )}
    >
      <span aria-hidden>{text}</span>
      <span className="sr-only">{label ? `${label}: ${spoken}` : spoken}</span>
    </span>
  );
};

/** "5 of 8": the number of environments with any access, used with more than four environments. */
export const EnvCountPill = ({ count, total }: { count: number; total: number }) => {
  const { t } = useT(I18N_MODULE);
  return (
    <span
      className={cn(
        "inline-flex h-5 items-center justify-center rounded px-1.5 text-xs font-medium",
        count === 0 ? "text-low-emphasis" : "bg-neutral-200 text-high-emphasis",
      )}
    >
      {count === 0 ? "–" : t("PROJECT_ACCESS.ENV_COUNT", { count, total })}
      <span className="sr-only">{t("PROJECT_ACCESS.ENV_COUNT_SPOKEN", { count, total })}</span>
    </span>
  );
};
