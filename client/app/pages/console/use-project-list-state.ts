import type { IProjectGroup } from "@/pages/console/console-models";
import { createStorage } from "@seliseblocks/genesis-os/utils";
import { useCallback, useMemo, useState } from "react";
import { getLatestProjectUpdate, getProjectGroupName } from "./project-list-utils";

export type ProjectViewMode = "grid" | "list";

export type ProjectSort = {
  property: "name" | "lastUpdatedDate";
  isDescending: boolean;
};

const DEFAULT_SORT: ProjectSort = {
  property: "lastUpdatedDate",
  isDescending: true,
};

const projectViewStorage = createStorage("local", { prefix: "console" });
const VIEW_MODE_KEY = "projectsViewMode";

const readViewMode = (): ProjectViewMode => {
  const storedValue = projectViewStorage.get<ProjectViewMode>(VIEW_MODE_KEY);
  return storedValue === "list" || storedValue === "grid" ? storedValue : "grid";
};

export const useProjectListState = (projectGroups: IProjectGroup[], environmentFilter?: string) => {
  const [viewMode, setViewMode] = useState<ProjectViewMode>(readViewMode);
  const [sort, setSort] = useState<ProjectSort>(DEFAULT_SORT);

  const visibleProjectGroups = useMemo(() => {
    return projectGroups
      .filter(
        (group) =>
          !environmentFilter ||
          group.projects.some((project) => project.environment === environmentFilter),
      )
      .sort((left, right) => {
        const comparison =
          sort.property === "name"
            ? getProjectGroupName(left).localeCompare(getProjectGroupName(right))
            : getLatestProjectUpdate(left) - getLatestProjectUpdate(right);

        return sort.isDescending ? -comparison : comparison;
      });
  }, [environmentFilter, projectGroups, sort]);

  const persistViewMode = useCallback((nextViewMode: ProjectViewMode) => {
    setViewMode(nextViewMode);
    projectViewStorage.set(VIEW_MODE_KEY, nextViewMode);
  }, []);

  return {
    setSort,
    setViewMode: persistViewMode,
    sort,
    viewMode,
    visibleProjectGroups,
  };
};
