import { consoleText } from "@/pages/console/console-text";
import { useEffect, type ReactNode } from "react";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { DefaultDoc } from "./default-doc";
import { SelfProject } from "./self-project";

export type ConsolePageProps = {
  /** The line above the page title, e.g. a greeting. */
  greeting?: ReactNode;
  environmentFilter?: string;
  onClearEnvironmentFilter?: () => void;
  canCreateProject?: boolean;
  /** Shows the workspace city above the projects. Hidden unless asked for (command palette). */
  showCity?: boolean;
  /** Puts the city away, from its own hide button. */
  onHideCity?: () => void;
  /** Sets the environment filter, for the city's environment chips. Omit to hide the chips. */
  onEnvironmentFilterChange?: (environment?: string) => void;
  onOpenCommands?: () => void;
};

export const ConsolePage = ({
  greeting,
  canCreateProject = false,
  environmentFilter,
  onClearEnvironmentFilter,
  onEnvironmentFilterChange,
  onOpenCommands,
  showCity = false,
  onHideCity,
}: ConsolePageProps) => {
  const { resetSelectedProject, resetTenantGroup } = useProjectStore();
  useEffect(() => {
    resetSelectedProject();
    resetTenantGroup();
  }, [resetSelectedProject, resetTenantGroup]);

  return (
    <div className="os-console frost-backdrop frost-scope flex min-h-[calc(100svh-59px)] flex-1 flex-col">
      <div className="mx-auto flex w-full max-w-[1280px] flex-1 flex-col gap-10 px-5 py-8 has-[[data-console-welcome]]:pt-0 sm:px-8 lg:py-10">
        <SelfProject
          greeting={greeting}
          canCreateProject={canCreateProject}
          environmentFilter={environmentFilter}
          onClearEnvironmentFilter={onClearEnvironmentFilter}
          onEnvironmentFilterChange={onEnvironmentFilterChange}
          showCity={showCity}
          onHideCity={onHideCity}
          onOpenCommands={onOpenCommands}
        />

        <section className="flex flex-col gap-3" aria-labelledby="console-resources-heading">
          <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-1">
            <h2
              id="console-resources-heading"
              className="text-[13px] font-bold uppercase tracking-[0.06em] text-high-emphasis"
            >
              {consoleText("RESOURCES")}
            </h2>
            <p className="text-[13px] text-muted-foreground">
              {consoleText("GUIDES_AND_TOOLS_TO_BUILD_DEPLOY_AND_GROW_WITH_BLOCKS")}
            </p>
          </div>
          <DefaultDoc />
        </section>
      </div>
    </div>
  );
};
