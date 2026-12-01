import type { ReactNode } from "react";
import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { OverviewSection } from "./overview-section";
import { OVERVIEW_ANCHORS, type GlanceStats } from "./overview-signals";

/** A loading bar that is valid inside a button (the kit's Skeleton is a div). */
const Placeholder = ({ className }: { className: string }) => (
  <span
    aria-hidden="true"
    data-skeleton=""
    className={`inline-block animate-pulse rounded-sm bg-muted align-middle ${className}`}
  />
);

type GlanceRow = {
  id: string;
  label: string;
  note: ReactNode;
  value: ReactNode;
  anchor: string;
};

/**
 * "At a glance" (the Overview board): the project's counts as a list of rows, label and
 * note on the left, the number on the right. Each row jumps to the section it summarises.
 */
export function GlanceCard({ stats }: { stats: GlanceStats }) {
  const { t, language } = useDashboardTranslations();
  const repos = stats.repositories;
  const loading = <Placeholder className="h-3.5 w-20" />;

  const rows: GlanceRow[] = [
    {
      id: "domains",
      label: t("CONSOLE.AREA_DOMAINS"),
      note: t("CONSOLE.GLANCE_DOMAINS_NOTE", {
        verified: stats.domains.verified,
        pending: stats.domains.pending,
      }),
      value: stats.domains.total,
      anchor: OVERVIEW_ANCHORS.domains,
    },
    {
      id: "custom-domains",
      label: t("CONSOLE.GLANCE_CUSTOM_DOMAINS"),
      note: t("CONSOLE.GLANCE_CUSTOM_DOMAINS_NOTE", { count: stats.customDomains.platform }),
      value: stats.customDomains.total,
      anchor: OVERVIEW_ANCHORS.domains,
    },
    {
      id: "repositories",
      label: t("CONSOLE.AREA_REPOSITORIES"),
      note: repos ? t("CONSOLE.GLANCE_REPOSITORIES_NOTE", { count: repos.deployed }) : loading,
      value: repos ? repos.total : <Placeholder className="h-6 w-6" />,
      anchor: OVERVIEW_ANCHORS.repositories,
    },
    {
      id: "last-deployment",
      label: t("CONSOLE.GLANCE_LAST_DEPLOYMENT"),
      note: !repos ? (
        loading
      ) : repos.latest ? (
        <span className="font-mono">{repos.latest.repoName}</span>
      ) : (
        t("CONSOLE.NO_DEPLOYMENTS_YET")
      ),
      value: !repos ? (
        <Placeholder className="h-6 w-16" />
      ) : repos.latest ? (
        <time
          dateTime={repos.latest.date.toISOString()}
          title={repos.latest.date.toLocaleString(language)}
          className="text-base"
        >
          {repos.latest.date.toLocaleDateString(language, { month: "short", day: "numeric" })}
        </time>
      ) : (
        <span className="text-base text-muted-foreground">{t("CONSOLE.NEVER")}</span>
      ),
      anchor: OVERVIEW_ANCHORS.repositories,
    },
  ];

  const jumpTo = (anchor: string) => {
    const target = document.getElementById(anchor);
    target?.scrollIntoView({ block: "start" });
    target?.focus({ preventScroll: true });
  };

  return (
    <OverviewSection title={t("CONSOLE.AT_A_GLANCE")} className="flex-[1_1_300px]">
      <ul className="p-2">
        {rows.map((row) => (
          <li key={row.id}>
            <button
              type="button"
              onClick={() => jumpTo(row.anchor)}
              className="flex min-h-[52px] w-full items-center justify-between gap-4 rounded-sm px-2.5 py-2 text-left transition-colors hover:bg-surface-warm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <span className="flex min-w-0 flex-col leading-[1.35]">
                <span className="text-[13px] font-semibold text-high-emphasis">{row.label}</span>
                <span className="truncate text-xs text-muted-foreground">{row.note}</span>
              </span>
              <span className="whitespace-nowrap text-xl font-medium tabular-nums tracking-[-0.03em] text-high-emphasis">
                {row.value}
              </span>
            </button>
          </li>
        ))}
      </ul>
    </OverviewSection>
  );
}
