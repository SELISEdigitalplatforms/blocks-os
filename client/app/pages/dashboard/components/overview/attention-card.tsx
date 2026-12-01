import { useState } from "react";
import { X } from "lucide-react";
import { useReducedMotion } from "framer-motion";
import { cn } from "@/lib/utils";
import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import type { AttentionItem, AttentionTone } from "./overview-signals";
import { OverviewSection } from "./overview-section";

const TONE_DOT: Record<AttentionTone, string> = {
  warn: "bg-earth",
  danger: "bg-destructive",
};

/** Scrolls to a section of the page and moves focus there, without animating under reduced motion. */
function useJumpTo() {
  const reduceMotion = useReducedMotion();
  return (anchor: string) => {
    const target = document.getElementById(anchor);
    if (!target) return;
    target.scrollIntoView({ block: "start", behavior: reduceMotion ? "auto" : "smooth" });
    target.focus({ preventScroll: true });
  };
}

/**
 * "Needs attention": one row per thing on this project someone should act on: the area, a
 * sentence naming it, the action, and a dismiss. Dismissals last for the visit; "Show
 * dismissed" brings them back.
 */
export function AttentionCard({ items }: { items: AttentionItem[] }) {
  const { t } = useDashboardTranslations();
  const jumpTo = useJumpTo();
  const [dismissed, setDismissed] = useState<ReadonlySet<string>>(() => new Set());
  const visible = items.filter((item) => !dismissed.has(item.id));
  const hasDismissed = visible.length < items.length;

  return (
    <OverviewSection
      title={t("CONSOLE.NEEDS_ATTENTION")}
      count={visible.length}
      tools={
        hasDismissed && (
          <button
            type="button"
            onClick={() => setDismissed(new Set())}
            className="h-8 rounded-sm px-2.5 text-[13px] font-semibold text-muted-foreground transition-colors hover:bg-surface-warm hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            {t("CONSOLE.SHOW_DISMISSED")}
          </button>
        )
      }
    >
      {visible.length === 0 ? (
        <div className="px-[18px] pb-6 pt-5 text-center">
          <p className="text-sm font-semibold text-high-emphasis">
            {t("CONSOLE.NOTHING_NEEDS_ATTENTION")}
          </p>
          <p className="mt-1 text-[13px] text-muted-foreground">
            {t("CONSOLE.NOTHING_NEEDS_ATTENTION_DESCRIPTION")}
          </p>
        </div>
      ) : (
        <ul>
          {visible.map((item) => {
            const text = t(item.text.key, item.text.values);
            return (
              <li
                key={item.id}
                className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-3 gap-y-1 border-t border-border/60 py-2 pl-[18px] pr-2.5 first:border-t-0 sm:min-h-[52px] sm:grid-cols-[128px_minmax(0,1fr)_auto_auto] sm:gap-x-4"
              >
                <span className="inline-flex items-center gap-2 text-[13px] font-semibold text-medium-emphasis">
                  <span
                    aria-hidden="true"
                    className={cn("h-[7px] w-[7px] shrink-0 rounded-full", TONE_DOT[item.tone])}
                  />
                  {t(`CONSOLE.AREA_${item.area}`)}
                </span>
                <span className="col-span-2 row-start-2 text-sm text-high-emphasis sm:col-span-1 sm:row-start-auto">
                  {text}
                </span>
                {item.action ? (
                  <button
                    type="button"
                    onClick={() => jumpTo(item.action!.anchor)}
                    className="row-start-3 inline-flex h-8 items-center justify-self-start whitespace-nowrap rounded-sm border border-border-default bg-card px-2.5 text-[13px] font-semibold text-high-emphasis transition-colors hover:bg-surface-warm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring sm:row-start-auto"
                  >
                    {t(item.action.key)}
                  </button>
                ) : (
                  <span className="hidden sm:block" />
                )}
                <button
                  type="button"
                  onClick={() => setDismissed((current) => new Set(current).add(item.id))}
                  aria-label={t("CONSOLE.DISMISS", { item: text })}
                  title={t("CONSOLE.DISMISS", { item: text })}
                  className="col-start-2 row-start-1 grid h-8 w-8 place-items-center justify-self-end rounded-sm text-muted-foreground transition-colors hover:bg-surface-warm hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring sm:col-start-auto sm:row-start-auto"
                >
                  <X className="h-3.5 w-3.5" aria-hidden="true" />
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </OverviewSection>
  );
}
