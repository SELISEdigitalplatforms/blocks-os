import { Loader2 } from "lucide-react";
import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

const MODULE = "localization.tools";

/** A wait announced politely: the spinner and its text, as the review step's "Checking again…". */
const Waiting = ({
  text,
  testId,
  children,
}: {
  text: string;
  testId: string;
  children?: ReactNode;
}) => (
  <output aria-live="polite" className="flex flex-col gap-1.5" data-testid={testId}>
    <span className="flex items-center gap-2 text-xs text-medium-emphasis">
      <Loader2 className="h-4 w-4 shrink-0 animate-spin" aria-hidden="true" />
      {text}
    </span>
    {children}
  </output>
);

/** Step 2 while the worker analyses the file (#305 §4 Step 2 analysing, H3, C17). */
export const ImportKeysAnalysing = ({ fileName }: { fileName: string }) => {
  const { t } = useT(MODULE);
  return (
    <Waiting text={t("IMPORT_KEYS_DIALOG.ANALYSING")} testId="import-analysing">
      <span className="break-all font-mono text-xs" data-testid="import-analysing-file">
        {fileName}
      </span>
      <span className="text-xs text-medium-emphasis">{t("IMPORT_KEYS_DIALOG.ANALYSING_HINT")}</span>
    </Waiting>
  );
};

/** The dialog looking for the caller's open review when it opens (#305 §4 Reopen). */
export const ImportKeysLoadingOpenReview = () => {
  const { t } = useT(MODULE);
  return (
    <Waiting
      text={t("IMPORT_KEYS_DIALOG.LOADING_OPEN_REVIEW")}
      testId="import-loading-open-review"
    />
  );
};
