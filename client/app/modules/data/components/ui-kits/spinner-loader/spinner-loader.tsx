import { ContentSkeleton } from "@/components/content-skeleton/content-skeleton";
import { useT } from "@seliseblocks/genesis-os/i18n";

/**
 * The analytics cards' loading state. Kept under its old name for its callers, but a chart-shaped
 * skeleton now rather than a spinner: it fills the card's fixed-height box.
 */
const SpinnerLoader = () => {
  const { t } = useT("data.shared");
  return (
    <ContentSkeleton variant="chart" className="h-full self-stretch" label={t("common:LOADING")} />
  );
};

export default SpinnerLoader;
