/** A role of the project's IAM (OS `GET functionapp/functions/{id}/access/roles`). */
export interface IAccessRole {
  slug: string;
  name: string;
  hasAccess: boolean;
}

/** A user who holds the function's permission directly (not by a role). */
export interface IAccessUser {
  id: string;
  name: string;
  email: string | null;
}

export interface IAccessPage<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

/**
 * The "Who can call" panel of one function for one organization (OS `GET functionapp/functions/{id}/access`).
 * `resource` is the saved `access.resource` of the caller's working copy; `registered`: an active IAM permission exists
 * for it in the organization (`permissionId` is its id, what IAM's role assign takes).
 */
export interface IFunctionAccessPanel {
  resource: string | null;
  organizationId: string;
  registered: boolean;
  archived: boolean;
  permissionId: string | null;
  rolesWithAccess: IAccessRole[];
  rolesWithAccessTotal: number;
  roleTotal: number;
  directUserTotal: number;
}
