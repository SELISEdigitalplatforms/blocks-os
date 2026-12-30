import { PermissionSeverityLevel, type CreatePermissionPayload } from "@blocks-idp/iam/models/permission";
import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { permissionService } from "@blocks-idp/iam/services/permission.service";
import { isErrorWithErrors } from "@/lib/error";

/** `fn::<function id>::<8 random [a-z0-9]>`: unique in the project, never changes (also not on rename). */
export const PERMISSION_SUFFIX_LENGTH = 8;
/** A duplicate name picks a new suffix, at most this many tries in all. */
export const MAX_CREATE_TRIES = 3;
/** IAM group = the resource's service prefix (`fn`), same as the access migration writes. */
export const FUNCTIONS_RESOURCE_GROUP = "fn";
/** The organization IAM creates permissions in; IAM copies them to the other organizations. */
const DEFAULT_ORGANIZATION = "default";
/** IAM's answer when a permission with the same resource exists (`CreatePermissionValidator`). */
const ALREADY_EXISTS = "Resource_Already_Exists";
/** IAM resource types (`RESOURCE_TYPE` of the Permissions page): Endpoint needs `a::b::c`. */
const ENDPOINT_TYPE = 1;
const FRONTEND_ACTION_TYPE = 2;
const LOOKUP_PAGE = 50;

const SUFFIX_CHARS = "abcdefghijklmnopqrstuvwxyz0123456789";
// 252 = 7 × 36: bytes at or above it are skipped so every character is equally likely.
const FAIR_BYTE_LIMIT = 252;

/** 8 characters [a-z0-9] from the browser's crypto random. */
export const randomSuffix = (): string => {
  const out: string[] = [];
  const bytes = new Uint8Array(PERMISSION_SUFFIX_LENGTH * 2);
  while (out.length < PERMISSION_SUFFIX_LENGTH) {
    globalThis.crypto.getRandomValues(bytes);
    for (const byte of bytes) {
      if (byte < FAIR_BYTE_LIMIT && out.length < PERMISSION_SUFFIX_LENGTH) out.push(SUFFIX_CHARS[byte % SUFFIX_CHARS.length]);
    }
  }
  return out.join("");
};

export const newPermissionResource = (functionId: string, suffix: string = randomSuffix()) => `fn::${functionId}::${suffix}`;

export const permissionDescription = (functionId: string) => `Call the function "${functionId}"`;

/** Same rule as IAM's validator: Endpoint only for `Service::Controller::Action`, anything else is a frontend action. */
const resourceTypeOf = (resource: string) => {
  const parts = resource.split("::");
  return parts.length === 3 && parts.every((part) => part.trim().length > 0) ? ENDPOINT_TYPE : FRONTEND_ACTION_TYPE;
};

/** The payload the Permissions page sends for an endpoint-style permission, for one function. */
export const functionPermissionPayload = (functionId: string, resource: string): CreatePermissionPayload => ({
  name: resource,
  type: resourceTypeOf(resource),
  description: permissionDescription(functionId),
  resource,
  resourceGroup: FUNCTIONS_RESOURCE_GROUP,
  tags: [],
  dependentPermissions: [],
  isBuiltIn: false,
  permissionSeverity: PermissionSeverityLevel.None,
});

const mentionsAlreadyExists = (errors: unknown) => JSON.stringify(errors ?? null).includes(ALREADY_EXISTS);

/** An IAM refusal (any status) with its `errors`, so the screen can tell "no rights" (403) from the rest. */
export class PermissionCreateError extends Error {
  readonly status: number | null;
  readonly errors: unknown;

  constructor(message: string, status: number | null, errors: unknown) {
    super(message);
    this.name = "PermissionCreateError";
    this.status = status;
    this.errors = errors;
  }
}

/**
 * IAM refuses `permissions/create` for a caller without `blocks-iam::iam::mutate-permissions` (`[ProtectedEndPoint]`):
 * HTTP 403 with an empty or `errors` body, or 401 when the session has ended. Both mean "this user may not", not
 * "try again" (network and 5xx are the retryable ones).
 */
export const isNoRightsError = (error: unknown) => {
  const status = (error as { status?: unknown } | null)?.status;
  return status === 401 || status === 403;
};

const statusOf = (error: unknown) => {
  const status = (error as { status?: unknown } | null)?.status;
  return typeof status === "number" ? status : null;
};

/** One create call: "created", "exists" (the resource is already in IAM) or a thrown PermissionCreateError. */
const createOnce = async (functionId: string, resource: string): Promise<"created" | "exists"> => {
  let answer: { isSuccess?: boolean; errors?: unknown } | undefined;
  try {
    answer = await permissionService.addPermission(functionPermissionPayload(functionId, resource));
  } catch (error) {
    if (!isErrorWithErrors(error)) throw error;
    if (mentionsAlreadyExists(error.errors)) return "exists";
    throw new PermissionCreateError(tStatic(FUNCTION_APP_MODULE, "WHO_CAN_CALL.PERMISSION_REFUSED"), statusOf(error), error.errors);
  }
  if (answer?.isSuccess) return "created";
  if (mentionsAlreadyExists(answer?.errors)) return "exists";
  throw new PermissionCreateError(tStatic(FUNCTION_APP_MODULE, "WHO_CAN_CALL.PERMISSION_REFUSED"), null, answer?.errors ?? null);
};

/**
 * Creates the function's IAM permission through IAM's own `permissions/create` (the API of the OS Permissions page) and
 * returns its resource. With `existing` (a saved resource IAM does not have): that resource, "exists" counts as done.
 * Without: a new `fn::<id>::<suffix>`; a duplicate picks a new suffix, at most 3 tries.
 */
export const createFunctionPermission = async (functionId: string, existing?: string): Promise<string> => {
  if (existing) {
    await createOnce(functionId, existing);
    return existing;
  }
  for (let attempt = 0; attempt < MAX_CREATE_TRIES; attempt += 1) {
    const resource = newPermissionResource(functionId);
    if ((await createOnce(functionId, resource)) === "created") return resource;
  }
  throw new PermissionCreateError(tStatic(FUNCTION_APP_MODULE, "WHO_CAN_CALL.PERMISSION_NAMES_TAKEN"), null, null);
};

export interface IFoundPermission {
  resource: string;
  description: string;
}

/**
 * Which of `resources` IAM has (not archived), in the default organization: the same list call the Permissions page
 * makes, filtered by resource. Used by the Trigger page and the deploy check.
 */
export const lookupFunctionPermissions = async (resources: readonly string[]): Promise<Map<string, IFoundPermission>> => {
  const found = new Map<string, IFoundPermission>();
  const unique = [...new Set(resources)];
  for (let start = 0; start < unique.length; start += LOOKUP_PAGE) {
    const chunk = unique.slice(start, start + LOOKUP_PAGE);
    const answer = await permissionService.getPermissions({
      page: 0,
      pageSize: chunk.length,
      filter: { search: "", isBuiltIn: "", resources: chunk, isArchived: false },
      roles: [],
      projectKey: "",
      organizationId: DEFAULT_ORGANIZATION,
    });
    for (const permission of answer?.data ?? []) {
      if (chunk.includes(permission.resource) && !permission.isArchived)
        found.set(permission.resource, { resource: permission.resource, description: permission.description ?? "" });
    }
  }
  return found;
};

/**
 * The role slugs IAM lists on one permission (default organization), or null when IAM does not show it (not found, or the
 * caller may not read permissions). Null means "not known", never "no access".
 */
export const lookupPermissionRoles = async (resource: string): Promise<string[] | null> => {
  const answer = await permissionService.getPermissions({
    page: 0,
    pageSize: 1,
    filter: { search: "", isBuiltIn: "", resources: [resource], isArchived: false },
    roles: [],
    projectKey: "",
    organizationId: DEFAULT_ORGANIZATION,
  });
  const found = (answer?.data ?? []).find((permission) => permission.resource === resource && !permission.isArchived);
  return found ? (found.roles ?? []) : null;
};
