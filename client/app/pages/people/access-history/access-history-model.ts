/**
 * The texts of one access history entry (SPEC38 §4), without any React.
 *
 * "Added", "Removed", the counts and the menu names are worked out here from the recorded lists
 * and the list of actions the owner's page already uses (`ProjectAccess/Features`), so the history
 * and "See changes" always agree. A recorded operation that is no longer in the list keeps its id
 * (C12); the client holds no list of sensitive actions and reads each action's `warn`.
 */
import { tStatic } from "@seliseblocks/genesis-os";
import type {
  IAccessHistoryEntry,
  IAccessHistoryEnvironment,
  IProjectFeature,
  IProjectFeatureOperation,
} from "@blocks-identifier/models/project-access.model";
import { ALL, allGrants } from "../project-access/grant-model";
import {
  I18N_MODULE,
  PROJECT_ACTION_KEYS,
  PROJECT_MENU_KEYS,
  environmentName,
  featureName,
  operationName,
  operationWarning,
  textOf,
} from "../project-access/access-labels";

const text = (key: string, params?: Readonly<Record<string, string | number>>) =>
  tStatic(I18N_MODULE, `ACCESS_HISTORY.${key}`, params);

/** What changed for one menu in one place (an environment, or the whole project). */
export interface MenuDiff {
  menu: string;
  /** "Email Management in Staging", or "People in the whole project". */
  heading: string;
  added: string[];
  removed: string[];
  /** "Read mailbox: Opens sent and received emails" for each added action with a warning. */
  warnings: string[];
}

/** One block of "Show details". */
export type DetailBlock =
  { kind: "menu"; diff: MenuDiff } | { kind: "full"; heading: string; text: string; note?: string };

export interface EntryView {
  title: string;
  line: string | null;
  details: DetailBlock[];
  environments: string[];
  person: string;
  changedBy: string;
}

const splitGrant = (grant: string) => {
  const index = grant.indexOf("::");
  return index < 0
    ? { feature: grant, operation: "" }
    : { feature: grant.slice(0, index), operation: grant.slice(index + 2) };
};

const isFull = (grants?: string[] | null) => (grants ?? []).includes(ALL);

/** A stored list as the set of actions it gives: `*` stands for every action in the list. */
const expand = (grants: string[] | null | undefined, features: readonly IProjectFeature[]) =>
  new Set(isFull(grants) ? allGrants(features) : (grants ?? []).filter((grant) => grant !== ALL));

const findOperation = (
  features: readonly IProjectFeature[],
  featureId: string,
  operationId: string,
): { feature: IProjectFeature | undefined; operation: IProjectFeatureOperation } => {
  const feature = features.find((candidate) => candidate.id === featureId);
  const operation = feature?.operations.find((op) => op.id === operationId);
  return { feature, operation: operation ?? { id: operationId } };
};

/** The name of the place: an environment's recorded name ("Staging"), or "the whole project". */
const placeName = (environment: IAccessHistoryEnvironment) =>
  environmentName(environment.name || environment.tenantId);

/** Differences of console menus in one environment, in list order, unknown menus last. */
const environmentDiffs = (
  environment: IAccessHistoryEnvironment,
  features: readonly IProjectFeature[],
): MenuDiff[] => {
  // Without the list, "*" cannot be expanded: show no actions rather than wrong ones (C12).
  if (features.length === 0 && (isFull(environment.before) || isFull(environment.after))) return [];
  const before = expand(environment.before, features);
  const after = expand(environment.after, features);
  const byFeature = new Map<string, { added: string[]; removed: string[] }>();
  const touch = (grant: string, side: "added" | "removed") => {
    const { feature } = splitGrant(grant);
    const entry = byFeature.get(feature) ?? { added: [], removed: [] };
    entry[side].push(grant);
    byFeature.set(feature, entry);
  };
  for (const grant of after) if (!before.has(grant)) touch(grant, "added");
  for (const grant of before) if (!after.has(grant)) touch(grant, "removed");

  const order = features.map((feature) => feature.id);
  const rank = (id: string) => (order.includes(id) ? order.indexOf(id) : order.length);
  const place = placeName(environment);
  return [...byFeature.entries()]
    .sort(([left], [right]) => rank(left) - rank(right) || left.localeCompare(right))
    .map(([featureId, change]) => {
      const feature = features.find((candidate) => candidate.id === featureId);
      const menu = featureName(feature ?? { id: featureId, label: featureId });
      const label = (grant: string) => {
        const found = findOperation(features, featureId, splitGrant(grant).operation);
        return operationName(featureId, found.operation);
      };
      const warnings = change.added
        .map((grant) => {
          const found = findOperation(features, featureId, splitGrant(grant).operation);
          const warning = found.feature ? operationWarning(featureId, found.operation) : null;
          return warning
            ? text("ACTION_WARNING", { action: operationName(featureId, found.operation), warning })
            : null;
        })
        .filter((warning): warning is string => Boolean(warning));
      return {
        menu,
        heading: text("MENU_IN_PLACE", { menu, place }),
        added: change.added.map(label),
        removed: change.removed.map(label),
        warnings,
      };
    });
};

/** Differences of project menus ("People in the whole project"). */
const projectDiffs = (project: { before: string[]; after: string[] }): MenuDiff[] => {
  const before = new Set(project.before ?? []);
  const after = new Set(project.after ?? []);
  const byMenu = new Map<string, { added: string[]; removed: string[] }>();
  const touch = (grant: string, side: "added" | "removed") => {
    const { feature } = splitGrant(grant);
    const entry = byMenu.get(feature) ?? { added: [], removed: [] };
    entry[side].push(textOf(PROJECT_ACTION_KEYS, grant) ?? grant);
    byMenu.set(feature, entry);
  };
  for (const grant of after) if (!before.has(grant)) touch(grant, "added");
  for (const grant of before) if (!after.has(grant)) touch(grant, "removed");
  return [...byMenu.entries()].map(([menuId, change]) => {
    const menu = textOf(PROJECT_MENU_KEYS, menuId) ?? menuId;
    return {
      menu,
      heading: text("MENU_IN_WHOLE_PROJECT", { menu }),
      added: change.added,
      removed: change.removed,
      warnings: [],
    };
  });
};

const countLine = (diff: MenuDiff) => {
  if (diff.added.length > 0 && diff.removed.length > 0) {
    return text("MENU_ACTIONS_CHANGED", {
      menu: diff.menu,
      count: diff.added.length + diff.removed.length,
    });
  }
  if (diff.added.length > 0) {
    return text("MENU_ACTIONS_ADDED", { menu: diff.menu, count: diff.added.length });
  }
  return text("MENU_ACTIONS_REMOVED", { menu: diff.menu, count: diff.removed.length });
};

/** An environment that became Full, with the design's text of the confirmation box. */
const fullBlock = (environment: IAccessHistoryEnvironment): DetailBlock => ({
  kind: "full",
  heading: placeName(environment),
  text: tStatic(I18N_MODULE, "SENSITIVE_CONFIRM.FULL_ACCESS"),
  note: tStatic(I18N_MODULE, "SENSITIVE_CONFIRM.FULL_INCLUDES"),
});

const accessChanged = (entry: IAccessHistoryEntry, features: readonly IProjectFeature[]) => {
  const details: DetailBlock[] = [];
  let becameFull = false;
  const diffs: MenuDiff[] = [];
  for (const environment of entry.environments) {
    if (isFull(environment.after) && !isFull(environment.before)) {
      becameFull = true;
      details.push(fullBlock(environment));
      continue;
    }
    const environmentChanges = environmentDiffs(environment, features);
    diffs.push(...environmentChanges);
    details.push(...environmentChanges.map((diff): DetailBlock => ({ kind: "menu", diff })));
  }
  if (entry.project) {
    const projectChanges = projectDiffs(entry.project);
    diffs.push(...projectChanges);
    details.push(...projectChanges.map((diff): DetailBlock => ({ kind: "menu", diff })));
  }
  let line: string | null = null;
  if (becameFull) line = text("FULL_ACCESS_GIVEN");
  else if (diffs.length === 1) line = countLine(diffs[0]);
  else if (diffs.length > 1) line = text("MENUS_CHANGED", { count: diffs.length });
  return { title: text("KIND_ACCESS_CHANGED"), line, details };
};

/** What a removed row held: "Full access", or each menu under "Removed:". */
const removedDetails = (entry: IAccessHistoryEntry, features: readonly IProjectFeature[]) =>
  entry.environments.flatMap((environment): DetailBlock[] => {
    if (isFull(environment.before)) {
      return [{ kind: "full", heading: placeName(environment), text: text("FULL_ACCESS") }];
    }
    return environmentDiffs({ ...environment, after: null }, features).map((diff) => ({
      kind: "menu",
      diff,
    }));
  });

const personText = (person: { name?: string | null; email?: string | null } | null | undefined) =>
  person?.name || person?.email || text("UNKNOWN");

/** The environments column: recorded names, "Whole project", or "All environments". */
const environmentLabels = (entry: IAccessHistoryEntry) => {
  if (entry.kind === "OwnershipTransferred") return [text("ALL_ENVIRONMENTS")];
  if (entry.environments.length === 0) return entry.project ? [text("WHOLE_PROJECT")] : [];
  return entry.environments.map(placeName);
};

export const describeEntry = (
  entry: IAccessHistoryEntry,
  features: readonly IProjectFeature[],
): EntryView => {
  const common = {
    environments: environmentLabels(entry),
    person: personText(entry.person),
    changedBy: personText(entry.changedBy),
  };
  switch (entry.kind) {
    case "AccessChanged":
      return { ...common, ...accessChanged(entry, features) };
    case "Invited": {
      const startsEmpty =
        entry.environments.length > 0 &&
        entry.environments.every((env) => Array.isArray(env.after) && env.after.length === 0);
      return {
        ...common,
        title: entry.alreadyMember ? text("KIND_ADDED_TO_ENVIRONMENT") : text("KIND_INVITED"),
        line: startsEmpty ? text("STARTS_WITH_NO_MENUS") : null,
        details: [],
      };
    }
    case "Joined": {
      const holdsAccess = entry.environments.some((env) => (env.after ?? []).length > 0);
      return {
        ...common,
        title: text("KIND_JOINED"),
        line: holdsAccess ? text("ACCESS_NOW_APPLIES") : null,
        details: [],
      };
    }
    case "Removed":
      return {
        ...common,
        title: entry.stillMember ? text("KIND_REMOVED_FROM_ENVIRONMENT") : text("KIND_REMOVED"),
        line: entry.stillMember ? null : text("LOST_ALL_ACCESS"),
        details: removedDetails(entry, features),
      };
    case "OwnershipTransferred":
      return {
        ...common,
        title: text("KIND_OWNERSHIP_TRANSFERRED"),
        line: text("KEEPS_FULL_ACCESS", { person: common.changedBy }),
        details: [],
      };
    default:
      return { ...common, title: entry.kind, line: null, details: [] };
  }
};
