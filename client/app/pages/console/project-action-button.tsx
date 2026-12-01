import { consoleText } from "@/pages/console/console-text";
import { Button } from "@/components/ui-kits/button/button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import type { IProject } from "@/pages/console/console-models";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { Settings2 } from "lucide-react";
import { useProjectOverviewRedirect } from "./use-project-overview-redirect";

type ProjectActionButtonProps = {
  project: IProject;
  isShared: boolean;
  canOpen?: boolean;
};

const getActionLabels = (canOpen: boolean) => {
  if (canOpen) {
    return {
      get accessibleLabel() {
        return consoleText("CONFIGURE_PROJECT");
      },
      get tooltipLabel() {
        return consoleText("CONFIGURE_PROJECT_59");
      },
    };
  }
  return {
    get accessibleLabel() {
      return consoleText("PROJECT_ACCESS_UNAVAILABLE");
    },
    get tooltipLabel() {
      return consoleText("PROJECT_ACCESS_UNAVAILABLE");
    },
  };
};

export const ProjectActionButton = ({
  project,
  isShared,
  canOpen = true,
}: ProjectActionButtonProps) => {
  const { setTenantGroup } = useProjectStore();
  const { handleClick, isDisabled, isFetching } = useProjectOverviewRedirect({
    tenantGroupId: project.tenantGroupId,
  });

  const isActionDisabled = !canOpen || isDisabled || isFetching;
  const { accessibleLabel, tooltipLabel } = getActionLabels(canOpen);

  const onClick = () => {
    setTenantGroup(project.tenantGroupId);
    handleClick();
  };

  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <Button
          size="icon"
          data-testid={isShared ? "project-card-open-shared" : "project-card-configure"}
          variant="ghost"
          className="text-primary hover:bg-primary/10 h-8 w-8 shrink-0 transition-colors"
          disabled={isActionDisabled}
          onClick={onClick}
          aria-label={accessibleLabel}
          title={tooltipLabel}
        >
          <Settings2 size={16} />
        </Button>
      </TooltipTrigger>
      <TooltipContent>{tooltipLabel}</TooltipContent>
    </Tooltip>
  );
};
