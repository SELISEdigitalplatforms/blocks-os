/**
 * When the owner's "Save changes" asks first (SPEC38 §6.4), without any React.
 *
 * Built from what the page already has: the saved state, the edits and the list of actions with
 * their `warn` text. The client holds no list of sensitive actions; an action is sensitive when the
 * list gives it a warning.
 */
import type {
  IProjectFeature,
  IProjectFeatureOperation,
} from "@blocks-identifier/models/project-access.model";
import { envChanges, type EnvDraft } from "./grant-model";

/** One environment column of the access page, as the page builds it. */
export interface SensitiveColumn {
  key: string;
  /** "Staging". */
  full: string;
  /** The person is in this environment. */
  enabled: boolean;
  saved: EnvDraft;
  draft: EnvDraft;
}

export type SensitiveBlock =
  | { kind: "full"; key: string; environment: string }
  | {
      kind: "menu";
      key: string;
      environment: string;
      feature: IProjectFeature;
      operations: IProjectFeatureOperation[];
    };

/**
 * Per environment the person is in: one Full block when it becomes Full and was not; else one
 * block per menu with each newly ticked action that has a warning (a `view` added by the "View is
 * included" rule counts). An environment that was Full gives nothing new; removals never count.
 * Project menus are not columns here, so they never open the box.
 */
export const sensitiveChanges = (
  columns: readonly SensitiveColumn[],
  features: readonly IProjectFeature[],
): SensitiveBlock[] => {
  const blocks: SensitiveBlock[] = [];
  for (const column of columns) {
    if (!column.enabled || column.saved.full) continue;
    if (column.draft.full) {
      blocks.push({ kind: "full", key: column.key, environment: column.full });
      continue;
    }
    for (const change of envChanges(column.saved, column.draft, features).menus) {
      const operations = change.adds.filter((operation) => Boolean(operation.warn));
      if (operations.length > 0) {
        blocks.push({
          kind: "menu",
          key: `${column.key}-${change.feature.id}`,
          environment: column.full,
          feature: change.feature,
          operations,
        });
      }
    }
  }
  return blocks;
};
