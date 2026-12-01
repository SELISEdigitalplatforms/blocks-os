import type { IProjectGroup as ProjectGroup } from "@seliseblocks/genesis-os/models";

export type { IProject } from "@seliseblocks/genesis-os/models";

export interface IProjectGroup extends ProjectGroup {
  description?: string | null;
  repositoryLinks?: string[];
}
