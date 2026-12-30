/**
 * The rules of the owner's "Project access" screen, without any React (SPEC37 §4, §6).
 *
 * What can be granted comes from the server (`ProjectAccess/Features`); nothing here knows a menu
 * or an action by name except `view`, the read action every rule treats specially.
 */
import type {
  IProjectFeature,
  IProjectFeatureOperation,
} from "@blocks-identifier/models/project-access.model";

export const VIEW = "view";
export const ALL = "*";

export const grantOf = (featureId: string, operationId: string) => `${featureId}::${operationId}`;

/** One environment as the owner is editing it. `full` stores `["*"]` (also menus added later). */
export interface EnvDraft {
  full: boolean;
  grants: ReadonlySet<string>;
}

export const EMPTY_ENV: EnvDraft = { full: false, grants: new Set() };

/** Every grant the feature list offers, in list order. */
export const allGrants = (features: readonly IProjectFeature[]) =>
  features.flatMap((feature) => feature.operations.map((op) => grantOf(feature.id, op.id)));

export const hasView = (feature: IProjectFeature) =>
  feature.operations.some((op) => op.id === VIEW);

/**
 * A stored list as a draft: `*` becomes full, and a grant the feature list does not offer is
 * left out, so it is neither shown nor sent back (C8).
 */
export const fromStored = (
  stored: readonly string[] | null | undefined,
  features: readonly IProjectFeature[],
): EnvDraft => {
  const list = stored ?? [];
  if (list.includes(ALL)) return { full: true, grants: new Set(allGrants(features)) };
  const known = new Set(allGrants(features));
  return { full: false, grants: new Set(list.filter((grant) => known.has(grant))) };
};

/** The list to store: `["*"]` for full, otherwise the grants in feature-list order. */
export const toStored = (draft: EnvDraft, features: readonly IProjectFeature[]): string[] =>
  draft.full ? [ALL] : allGrants(features).filter((grant) => draft.grants.has(grant));

export const sameEnv = (a: EnvDraft, b: EnvDraft, features: readonly IProjectFeature[]) => {
  const left = toStored(a, features);
  const right = toStored(b, features);
  return left.length === right.length && left.every((grant, index) => grant === right[index]);
};

/** Leaves full (`*`) for an explicit list as soon as anything is changed by hand (C5). */
const editable = (draft: EnvDraft, features: readonly IProjectFeature[]) =>
  draft.full ? new Set(allGrants(features)) : new Set(draft.grants);

/** `view` follows the other actions: held while any other action of the menu is held (C4). */
const withView = (grants: Set<string>, feature: IProjectFeature) => {
  if (!hasView(feature)) return grants;
  const others = feature.operations.some(
    (op) => op.id !== VIEW && grants.has(grantOf(feature.id, op.id)),
  );
  if (others) grants.add(grantOf(feature.id, VIEW));
  return grants;
};

/** Ticks or unticks one action. Unticking `view` while another action is held changes nothing. */
export const toggleGrant = (
  draft: EnvDraft,
  features: readonly IProjectFeature[],
  feature: IProjectFeature,
  operationId: string,
  checked: boolean,
): EnvDraft => {
  const grants = editable(draft, features);
  const grant = grantOf(feature.id, operationId);
  if (checked) grants.add(grant);
  else grants.delete(grant);
  return { full: false, grants: withView(grants, feature) };
};

/** The "All actions" row of one menu. */
export const setMenuAll = (
  draft: EnvDraft,
  features: readonly IProjectFeature[],
  feature: IProjectFeature,
  checked: boolean,
): EnvDraft => {
  const grants = editable(draft, features);
  for (const op of feature.operations) {
    const grant = grantOf(feature.id, op.id);
    if (checked) grants.add(grant);
    else grants.delete(grant);
  }
  return { full: false, grants };
};

export type Level = "none" | "view" | "full" | "custom";

/** None, View only or Full for a set of menus (a group) in one environment (H3). */
export const setLevel = (
  draft: EnvDraft,
  features: readonly IProjectFeature[],
  scope: readonly IProjectFeature[],
  level: Exclude<Level, "custom">,
): EnvDraft => {
  const grants = editable(draft, features);
  for (const feature of scope) {
    for (const op of feature.operations) {
      const grant = grantOf(feature.id, op.id);
      const on = level === "full" || (level === "view" && op.id === VIEW);
      if (on) grants.add(grant);
      else grants.delete(grant);
    }
  }
  return { full: false, grants };
};

/** None, View only or Full for the whole environment: Full stores `*`. */
export const setEnvironmentLevel = (
  features: readonly IProjectFeature[],
  level: Exclude<Level, "custom">,
): EnvDraft =>
  level === "full"
    ? { full: true, grants: new Set(allGrants(features)) }
    : setLevel(EMPTY_ENV, features, features, level);

const heldOps = (draft: EnvDraft, feature: IProjectFeature): IProjectFeatureOperation[] =>
  feature.operations.filter((op) => draft.full || draft.grants.has(grantOf(feature.id, op.id)));

/** The level a set of menus is at; `custom` when it is mixed. */
export const levelOf = (draft: EnvDraft, scope: readonly IProjectFeature[]): Level => {
  if (scope.length === 0) return "none";
  let none = true;
  let full = true;
  let viewOnly = scope.some(hasView);
  for (const feature of scope) {
    const held = heldOps(draft, feature);
    if (held.length > 0) none = false;
    if (held.length !== feature.operations.length) full = false;
    const expected = hasView(feature) ? 1 : 0;
    if (held.length !== expected || (expected === 1 && held[0].id !== VIEW)) viewOnly = false;
  }
  if (none) return "none";
  if (full) return "full";
  return viewOnly ? "view" : "custom";
};

/** A mark in the menu list: `–`, `View`, `4/8` or `Full` (§4). */
export type Mark =
  | { kind: "none" }
  | { kind: "view" }
  | { kind: "full" }
  | { kind: "some"; held: number; total: number };

export const markOfMenu = (draft: EnvDraft, feature: IProjectFeature): Mark => {
  const held = heldOps(draft, feature);
  if (held.length === 0) return { kind: "none" };
  if (held.length === feature.operations.length) return { kind: "full" };
  if (held.length === 1 && held[0].id === VIEW) return { kind: "view" };
  return { kind: "some", held: held.length, total: feature.operations.length };
};

/** A closed group (or all console menus): the same marks, counting menus. */
export const markOfGroup = (draft: EnvDraft, scope: readonly IProjectFeature[]): Mark => {
  const marks = scope.map((feature) => markOfMenu(draft, feature));
  const withAccess = marks.filter((mark) => mark.kind !== "none").length;
  if (withAccess === 0) return { kind: "none" };
  if (marks.every((mark) => mark.kind === "full")) return { kind: "full" };
  if (withAccess === scope.length && marks.every((mark) => mark.kind === "view")) {
    return { kind: "view" };
  }
  return { kind: "some", held: withAccess, total: scope.length };
};

export const holdsAnyIn = (draft: EnvDraft, scope: readonly IProjectFeature[]) =>
  scope.some((feature) => heldOps(draft, feature).length > 0);

/** What changes for one menu in one environment. */
export interface MenuChange {
  feature: IProjectFeature;
  adds: IProjectFeatureOperation[];
  removes: IProjectFeatureOperation[];
}

export interface EnvChanges {
  /** The environment becomes `*`: "Full access, also to menus added later". */
  becomesFull: boolean;
  menus: MenuChange[];
}

export const envChanges = (
  saved: EnvDraft,
  draft: EnvDraft,
  features: readonly IProjectFeature[],
): EnvChanges => {
  const menus: MenuChange[] = [];
  for (const feature of features) {
    const before = new Set(heldOps(saved, feature).map((op) => op.id));
    const after = new Set(heldOps(draft, feature).map((op) => op.id));
    const adds = feature.operations.filter((op) => after.has(op.id) && !before.has(op.id));
    const removes = feature.operations.filter((op) => before.has(op.id) && !after.has(op.id));
    if (adds.length || removes.length) menus.push({ feature, adds, removes });
  }
  return { becomesFull: draft.full && !saved.full, menus };
};

/**
 * How many changes the bottom bar counts: one per changed menu and environment, and one for an
 * environment that becomes Full (or stops being Full without any menu changing).
 */
export const countEnvChanges = (changes: EnvChanges, changed: boolean) => {
  if (changes.becomesFull) return 1;
  if (changes.menus.length > 0) return changes.menus.length;
  return changed ? 1 : 0;
};

/** The People list summary of one environment (H11). */
export type Summary =
  { kind: "full" } | { kind: "view" } | { kind: "menus"; count: number } | { kind: "unset" };

export const summaryOf = (
  stored: readonly string[] | null | undefined,
  features: readonly IProjectFeature[],
): Summary => {
  const draft = fromStored(stored, features);
  if (draft.full) return { kind: "full" };
  const level = levelOf(draft, features);
  if (level === "none") return { kind: "unset" };
  if (level === "full") return { kind: "full" };
  if (level === "view") return { kind: "view" };
  const count = features.filter((feature) => heldOps(draft, feature).length > 0).length;
  return { kind: "menus", count };
};

/** Groups in the order the feature list first names them. */
export const groupFeatures = (features: readonly IProjectFeature[]) => {
  const groups: Array<{ id: string; label: string; features: IProjectFeature[] }> = [];
  for (const feature of features) {
    const id = feature.group ?? "";
    let group = groups.find((candidate) => candidate.id === id);
    if (!group) {
      group = { id, label: id, features: [] };
      groups.push(group);
    }
    group.features.push(feature);
  }
  return groups;
};
