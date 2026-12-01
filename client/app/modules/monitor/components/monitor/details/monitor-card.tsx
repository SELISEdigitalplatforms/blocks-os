import { SectionHeader } from "@/modules/monitor/components/common/page-header";
import { hasManagedRecipients } from "@/modules/monitor/components/alert-recipients/alert-recipients.utils";
import { ArrowRight, Layers } from "lucide-react";
import { GitHubIcon } from "@/modules/monitor/components/icons/github-icon";
import { RenderConditionally } from "@seliseblocks/genesis-os/components";
import { Link } from "react-router";
import { useT } from "@seliseblocks/genesis-os/i18n";

type IMonitorCard = {
  url: string;
  request: boolean;
  emails: string[];
  /** Effective source type; undefined when the API sent none. */
  monitorSourceType?: number;
  /** Where "Open Alert recipients" goes. */
  alertRecipientsPath: string;
  repoName?: string | null;
  externalServiceName?: string | null;
};

const MonitorCard = ({
  repoName,
  externalServiceName,
  url,
  request,
  emails,
  monitorSourceType,
  alertRecipientsPath,
}: IMonitorCard) => {
  const { t } = useT("monitor.monitors");
  return (
    <section
      aria-labelledby="monitor-general-heading"
      className="frost-card min-w-0 overflow-hidden"
    >
      <SectionHeader id="monitor-general-heading" title={t("MONITOR_CARD.GENERAL_INFORMATION")} />

      <div className="grid grid-cols-1 gap-x-8 gap-y-5 px-[18px] pb-5 pt-4 text-[13px] text-muted-foreground">
        {/* Tagged Service */}

        <div>
          <div className="mb-1 text-xs font-medium text-muted-foreground">
            {t("MONITOR_CARD.TAGGED_SERVICE")}
          </div>

          <RenderConditionally condition={!!repoName}>
            <div className="flex flex-wrap items-center gap-2">
              <span className="break-all text-muted-foreground">
                {t("MONITOR_CARD.DEPLOYED_SERVICE")}
              </span>
              <div className="flex flex-wrap items-center gap-1">
                <GitHubIcon aria-hidden="true" className="h-4 w-4 text-high-emphasis" />
                <span className="break-all font-mono text-xs text-high-emphasis">{repoName}</span>
              </div>
            </div>
          </RenderConditionally>

          <RenderConditionally condition={!!externalServiceName}>
            <div className="flex flex-wrap items-center gap-2">
              <span className="break-all text-muted-foreground">
                {t("MONITOR_CARD.MY_SERVICE")}
              </span>
              <div className="flex flex-wrap items-center gap-1">
                <Layers aria-hidden="true" size={14} className="text-high-emphasis" />
                <span className="break-all font-mono text-xs text-high-emphasis">
                  {externalServiceName}
                </span>
              </div>
            </div>
          </RenderConditionally>

          {!repoName && !externalServiceName && (
            <span className="text-high-emphasis">{t("MONITOR_CARD.NONE")}</span>
          )}
        </div>

        {/* URL to monitor */}
        <div>
          <div className="mb-1 text-xs font-medium text-muted-foreground">
            {request ? t("MONITOR_CARD.URL_TO_MONITOR") : t("MONITOR_CARD.HEARTBEAT_URL")}
          </div>
          <a
            href={url}
            className="break-all rounded-sm font-mono text-xs text-primary hover:underline focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
            target="_blank"
            rel="noopener noreferrer"
          >
            {url}
          </a>
        </div>

        {/* Monitor type */}
        <div>
          <div className="mb-1 text-xs font-medium text-muted-foreground">
            {t("MONITOR_CARD.MONITOR_TYPE")}
          </div>
          <div className="text-high-emphasis">
            {request ? t("MONITOR_CARD.HTTP_CHECK") : t("MONITOR_CARD.HEARTBEAT")}
          </div>
        </div>

        {/* Notification recipients: read-only, managed on the Alert recipients page (H12). */}
        {hasManagedRecipients(monitorSourceType) && (
          <div className="border-t border-border pt-4">
            <div className="mb-1.5 text-xs font-medium text-muted-foreground">
              {t("MONITOR_CARD.NOTIFICATION_RECIPIENTS")}
            </div>
            {emails.length > 0 ? (
              <ul
                className="flex flex-wrap items-center gap-1.5"
                aria-label={t("MONITOR_CARD.NOTIFICATION_RECIPIENTS")}
              >
                {emails.map((email) => (
                  <li key={email}>
                    <span className="inline-flex items-center rounded-full border border-border-default px-2.5 py-0.5 text-xs text-medium-emphasis">
                      {email}
                    </span>
                  </li>
                ))}
              </ul>
            ) : (
              <span className="text-muted-foreground">{t("MONITOR_CARD.NO_RECIPIENTS")}</span>
            )}
            <Link
              to={alertRecipientsPath}
              className="mt-2 inline-flex min-h-8 items-center gap-1 rounded-sm text-[13px] font-semibold text-primary hover:underline focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
            >
              {t("MONITOR_CARD.OPEN_ALERT_RECIPIENTS")}
              <ArrowRight aria-hidden="true" className="h-3.5 w-3.5" />
            </Link>
          </div>
        )}
      </div>
    </section>
  );
};

export default MonitorCard;
