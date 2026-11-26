import { useT } from "@seliseblocks/genesis-os/i18n";
import { LocalizationBreadcrumb } from "@/modules/localization/components/shared/localization-breadcrumb/localization-breadcrumb";
import LocalizationTimeline from "../localization-timeline/localization-timeline";

const MODULE = "localization.tools";

export function LanguageLogs() {
  const { t } = useT(MODULE);
  return (
    <div className="flex h-full w-full min-w-0 flex-col gap-5 p-6">
      <div className="hidden md:block">
        <LocalizationBreadcrumb currentTitle={t("LANGUAGE_LOGS.TITLE")} />
      </div>
      <LocalizationTimeline
        timelineQuery={{}}
        cardTitle={t("LANGUAGE_LOGS.TITLE")}
        cardDescription={t("LANGUAGE_LOGS.DESCRIPTION")}
      />
    </div>
  );
}
