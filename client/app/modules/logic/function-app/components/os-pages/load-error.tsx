import { useT } from "@seliseblocks/genesis-os";
import { AlertTriangle, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

interface ILoadErrorProps {
  onRetry: () => void;
  /** Defaults to "This page could not be loaded". */
  title?: string;
  description?: string;
  className?: string;
}

/** A page that failed to load, in the OS empty-state style, with a "Try again" button. Nothing was changed. */
export const LoadError = ({ onRetry, title, description, className }: Readonly<ILoadErrorProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <EmptyState
      className={className}
      icon={AlertTriangle}
      title={title ?? t("OS_PAGES.LOAD_ERROR_TITLE")}
      description={description ?? t("OS_PAGES.LOAD_ERROR_TEXT")}
      descriptionRole="alert"
      action={
        <Button variant="outline" className="gap-1.5" onClick={onRetry}>
          <RotateCcw className="h-4 w-4" />
          <span>{t("OS_PAGES.TRY_AGAIN")}</span>
        </Button>
      }
    />
  );
};
