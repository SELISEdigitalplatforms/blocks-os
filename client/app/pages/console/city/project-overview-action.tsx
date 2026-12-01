import type { IProjectGroup } from "@/pages/console/console-models";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import type { ReactNode } from "react";
import { canOpenProject } from "../project-list-utils";
import { useProjectOverviewRedirect } from "../use-project-overview-redirect";

/**
 * Hands its child the action that opens one project's overview — the same redirect the project
 * card's settings button uses — or `undefined` while that isn't possible (a shared project whose
 * owner granted nothing, or the redirect still preparing). A render prop, so the city can give
 * every building its own without breaking the rules of hooks in a loop.
 */
export function ProjectOverviewAction({
  group,
  children,
}: {
  group: IProjectGroup;
  children: (open: (() => void) | undefined) => ReactNode;
}) {
  const { setTenantGroup } = useProjectStore();
  const { handleClick, isDisabled, isFetching } = useProjectOverviewRedirect({
    tenantGroupId: group.tenantGroupId,
  });
  const openable = canOpenProject(group) && !isDisabled && !isFetching;
  return (
    <>
      {children(
        openable
          ? () => {
              setTenantGroup(group.tenantGroupId);
              handleClick();
            }
          : undefined,
      )}
    </>
  );
}
