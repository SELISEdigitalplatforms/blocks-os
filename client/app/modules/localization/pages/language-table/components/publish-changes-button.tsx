import { useId, useState } from "react";
import { AlertTriangle, LoaderCircle, Rocket } from "lucide-react";
import { useLanguageCode, useT, type TFunction } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/modules/localization/components/shared/tooltip/tooltip";
import { relativeTimeFromNow } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import type {
  LastPublished,
  PublishStatus,
  PublishStatusKind,
} from "@/modules/localization/utils/publish-status";

const LANGUAGE_TABLE_MODULE = "localization.language-table";

const ANNOUNCEMENTS: Partial<Record<PublishStatusKind, string>> = {
  pending: "PUBLISH_STATUS.ANNOUNCE_PENDING",
  publishing: "PUBLISH_STATUS.ANNOUNCE_PUBLISHING",
  clean: "PUBLISH_STATUS.ANNOUNCE_CLEAN",
  failed: "PUBLISH_STATUS.ANNOUNCE_FAILED",
};

const lastPublishedText = (
  t: TFunction,
  lastPublished: LastPublished,
  languageCode: string | undefined,
) => {
  const at = new Date(lastPublished.at);
  const relative = Number.isNaN(at.getTime()) ? "" : relativeTimeFromNow(at, languageCode || "en");
  return t("PUBLISH_STATUS.LAST_PUBLISHED", { relative, user: lastPublished.by || "-" });
};

/** The tooltip and accessible-description lines for a status; none while it is unknown. */
export const getPublishStatusLines = (
  t: TFunction,
  status: PublishStatus,
  isSlow: boolean,
  languageCode?: string,
): string[] => {
  const lines: string[] = [];
  switch (status.kind) {
    case "unknown":
      break;
    case "publishing":
      lines.push(t("PUBLISH_STATUS.PUBLISHING"));
      break;
    case "failed":
      lines.push(t("PUBLISH_STATUS.FAILED"));
      break;
    case "pending":
      lines.push(
        t("PUBLISH_STATUS.PENDING"),
        status.lastPublished
          ? lastPublishedText(t, status.lastPublished, languageCode)
          : t("PUBLISH_STATUS.NEVER_PUBLISHED"),
      );
      break;
    case "clean":
      if (status.lastPublished) {
        lines.push(
          t("PUBLISH_STATUS.CLEAN"),
          lastPublishedText(t, status.lastPublished, languageCode),
        );
      } else {
        lines.push(t("PUBLISH_STATUS.NOTHING_YET"));
      }
      break;
  }
  if (isSlow && status.kind !== "publishing" && status.kind !== "unknown") {
    lines.push(t("PUBLISH_STATUS.SLOW"));
  }
  return lines;
};

/** Announces status changes after the first load, once each, through a polite live region. */
const useStatusAnnouncement = (kind: PublishStatusKind, t: TFunction) => {
  const [tracked, setTracked] = useState<{
    kind: PublishStatusKind | null;
    announcement: string;
  }>({ kind: null, announcement: "" });
  // Adjusted while rendering (not in an effect): the first known status is not announced.
  if (kind !== "unknown" && kind !== tracked.kind) {
    const key = ANNOUNCEMENTS[kind];
    setTracked({ kind, announcement: tracked.kind !== null && key ? t(key) : "" });
  }
  return tracked.announcement;
};

interface PublishChangesButtonProps {
  status: PublishStatus;
  isSlow: boolean;
  disabled: boolean;
  onClick: () => void;
}

/** "Publish Changes" with a status dot, a status tooltip and a polite announcement of changes. */
export function PublishChangesButton({
  status,
  isSlow,
  disabled,
  onClick,
}: Readonly<PublishChangesButtonProps>) {
  const { t } = useT(LANGUAGE_TABLE_MODULE);
  const languageCode = useLanguageCode();
  const descriptionId = useId();
  const announcement = useStatusAnnouncement(status.kind, t);
  const lines = getPublishStatusLines(t, status, isSlow, languageCode);
  const isPublishing = status.kind === "publishing";
  const isFailed = status.kind === "failed";
  const showDot = isPublishing || isFailed || status.kind === "pending";

  return (
    <span className="relative inline-flex w-full sm:w-auto">
      <TooltipProvider>
        <Tooltip>
          <TooltipTrigger asChild>
            <Button
              onClick={onClick}
              size="default"
              variant="outline"
              className="w-full shadow-none sm:w-auto"
              disabled={disabled || isPublishing}
              aria-describedby={lines.length > 0 ? descriptionId : undefined}
              data-publish-status={status.kind}
            >
              {isPublishing ? (
                <LoaderCircle className="h-5 w-5 animate-spin lg:mr-2" aria-hidden="true" />
              ) : (
                <Rocket className="h-5 w-5 lg:mr-2" />
              )}
              <span className="sr-only lg:not-sr-only">{t("LANGUAGE_TABLE.PUBLISH_CHANGES")}</span>
            </Button>
          </TooltipTrigger>
          {lines.length > 0 && (
            <TooltipContent className="max-w-xs text-xs">
              <span className="flex items-start gap-1.5">
                {isFailed && (
                  <AlertTriangle
                    className="mt-0.5 h-3 w-3 shrink-0 text-blocks-error-800"
                    aria-hidden="true"
                  />
                )}
                <span>
                  {lines.map((line) => (
                    <span key={line} className="block">
                      {line}
                    </span>
                  ))}
                </span>
              </span>
            </TooltipContent>
          )}
        </Tooltip>
      </TooltipProvider>
      {showDot && (
        <span
          aria-hidden="true"
          data-testid="publish-status-dot"
          className={cn(
            "pointer-events-none absolute -end-1 -top-1 h-2 w-2 rounded-full ring-2 ring-background",
            isFailed ? "bg-base-error" : "bg-warning-500",
            isPublishing && "animate-pulse",
          )}
        />
      )}
      {lines.length > 0 && (
        <span id={descriptionId} className="sr-only">
          {lines.join(" ")}
        </span>
      )}
      <span role="status" aria-live="polite" className="sr-only">
        {announcement}
      </span>
    </span>
  );
}
