import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import type { IProject } from "@/models/project.model";
import { showErrorToast, showSuccessToast } from "@seliseblocks/genesis-os/utils";
import { ArrowUpRight, Rocket } from "lucide-react";
import { useMemo } from "react";
import { CopyButton } from "./copy-button";
import { resolveOnboardingGuide } from "./onboard-guide";
import { OnboardMarkdown } from "./onboard-markdown";
import { BOOTSTRAP_GUIDE_URL } from "./onboarding-guide.constant";

type OnboardDialogProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  project?: IProject;
};

export const OnboardDialog = ({ open, onOpenChange, project }: OnboardDialogProps) => {
  const { t } = useDashboardTranslations();
  const tenantId = project?.tenantId ?? "";

  const resolved = useMemo(() => resolveOnboardingGuide({ tenantId }), [tenantId]);

  const handleCopied = (succeeded: boolean) => {
    if (succeeded) {
      showSuccessToast({
        title: t("ONBOARD_DIALOG.INSTRUCTIONS_COPIED"),
        description: t("ONBOARD_DIALOG.PASTE_THEM_INTO_YOUR_CODING"),
      });
      return;
    }
    showErrorToast({ errors: { clipboard: t("ONBOARD_DIALOG.COULD_NOT_COPY_THE_INSTRUCTIONS") } });
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="flex max-h-[88vh] w-[95vw] max-w-2xl flex-col gap-0 overflow-hidden rounded-lg p-0">
        <DialogHeader className="space-y-0 border-b border-border/60 px-6 py-5 pr-12 text-left">
          <div className="flex items-start gap-3">
            <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-sm bg-primary/10 text-primary">
              <Rocket className="h-5 w-5" aria-hidden="true" />
            </span>
            <div className="min-w-0">
              <DialogTitle className="text-lg font-semibold leading-6 tracking-tight text-high-emphasis">
                {t("ONBOARD_DIALOG.BOOTSTRAP_WITH_AN_AI_AGENT")}{" "}
              </DialogTitle>
              <DialogDescription className="mt-1 text-sm leading-5">
                {t("CONSOLE.BOOTSTRAP_DESCRIPTION")}{" "}
              </DialogDescription>
            </div>
          </div>
        </DialogHeader>

        <div className="min-h-0 flex-1 space-y-4 overflow-y-auto px-6 py-5">
          <div className="rounded-md border border-border-default bg-surface-app p-4">
            <OnboardMarkdown markdown={resolved.markdown} />
            <div className="mt-3 flex justify-end">
              <CopyButton
                text={resolved.markdown}
                label={t("ONBOARD_DIALOG.COPY_INSTRUCTIONS")}
                showLabel
                variant="default"
                onCopied={handleCopied}
              />
            </div>
          </div>
          <p className="text-sm leading-6 text-muted-foreground">
            {t("CONSOLE.BOOTSTRAP_EXPLANATION")}{" "}
            <a
              href={BOOTSTRAP_GUIDE_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex items-center gap-1 whitespace-nowrap font-medium text-primary underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              {t("CONSOLE.SEE_WHAT_IT_DOES")}{" "}
              <ArrowUpRight className="h-3.5 w-3.5" aria-hidden="true" />
            </a>
          </p>
        </div>
      </DialogContent>
    </Dialog>
  );
};
