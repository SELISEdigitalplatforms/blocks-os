/**
 * Project access grants — what an owner has given a contributor inside one project group.
 *
 * Three layers exist and only the third lives here:
 *  1. tenant RBAC        — token roles vs `blocks-os::area::action` resource names
 *  2. membership         — a ProjectPeoples row per (person, environment)
 *  3. project access     — this. `menu::action` grants, owner-granted, group-wide.
 *
 * `menuId` matches the ids in `constants/navigation-menus.ts`, so a grant maps straight onto a
 * sidebar entry with no translation table in between.
 */

/** Roles inside one project group. Derived server-side from ProjectPeoples, never stored. */
export type ProjectRole = "owner" | "contributor";

/** One menu and the actions granted inside it. */
export interface IMenuGrant {
  menuId: string;
  actions: string[];
}

export interface IGetMyAccessResponse {
  role: ProjectRole;
  isOwner: boolean;
  /** Only menus with at least one granted action. Owners get the whole catalog. */
  menus: IMenuGrant[];
  /**
   * Environments this person belongs to. Project menus govern the project pages only; the
   * environments stay reachable either way. Returned so "no menus" is never shown as
   * "no access at all".
   */
  environments: string[];
  /**
   * What the caller holds in each environment where they are an accepted member, by tenant id:
   * `["*"]` for an owner, full access, or while the check is off; `[]` for nothing (SPEC36).
   */
  environmentAccess?: Record<string, string[]>;
  /** The project owner's display name, or null when the server does not know it. */
  ownerName?: string | null;
  isSuccess: boolean;
  errors: unknown | null;
}

/** One operation of a grantable console menu, as the server's feature list names it. */
export interface IProjectFeatureOperation {
  id: string;
  label?: string | null;
  warn?: string | null;
}

/** One grantable console menu (feature). The list comes from the server; it carries no endpoints. */
export interface IProjectFeature {
  id: string;
  label?: string | null;
  group?: string | null;
  order?: number | null;
  note?: string | null;
  rootOnly: boolean;
  operations: IProjectFeatureOperation[];
}

export interface IGetProjectFeaturesResponse {
  features: IProjectFeature[];
  isSuccess: boolean;
  errors: unknown | null;
}

/** Only what changed: `project` when a project menu changed, one full list per changed environment. */
export interface ISaveProjectAccessPayload {
  projectGroupId: string;
  userId: string;
  project?: string[];
  environments?: Record<string, string[]>;
}

export interface ISaveProjectAccessResponse {
  project?: string[] | null;
  environments?: Record<string, string[]>;
  isSuccess: boolean;
  errors: unknown | null;
}

export interface ISaveAccessPolicyPayload {
  projectGroupId: string;
  userId: string;
  accessPolicies: string[];
}

export interface ISaveAccessPolicyResponse {
  accessPolicies: string[];
  isSuccess: boolean;
  errors: unknown | null;
}

/** Composes a grant string. Two segments, deliberately unlike the three-segment RBAC names. */
export const toPolicy = (menuId: string, action: string) => `${menuId}::${action}`;

/** The read action. Implied by holding any other action on the same menu. */
export const VIEW_ACTION = "view";
