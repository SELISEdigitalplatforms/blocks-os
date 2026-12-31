import type { IPermission } from "@blocks-idp/iam/models/permission";
import type { IRole } from "@blocks-idp/iam/models/role";
import { createPermissionStub } from "@blocks-idp/iam/utils/permission-stub";
import { createRoleStub } from "@blocks-idp/iam/utils/role-stub";
import { z } from "zod";
import type {
  ISettingsSaveSignupConfigPayload,
  ISettingsSignupConfig,
} from "@blocks-idp/settings/models/settings.model";

export const signupSettingsFormSchema = z.object({
  isEmailPasswordSignUpEnabled: z.boolean(),
  isEmailOtpSignUpEnabled: z.boolean(),
  defaultRolesForNewUser: z.array(z.string()),
  defaultPermissionsForNewUser: z.array(z.string()),
});

export type SignupSettingsFormValues = z.infer<typeof signupSettingsFormSchema>;

export const resolveSignupRoles = (roleSlugs: string[], availableRoles: IRole[]): IRole[] => {
  const bySlug = new Map(availableRoles.map((role) => [role.slug, role]));

  return roleSlugs.map((slug) => bySlug.get(slug) ?? createRoleStub({ slug }));
};

/**
 * The backend stores a user's granted permissions as resources (they are matched against
 * `Permission.Resource`), so resources — not names — are the saved identity here, exactly as
 * role slugs are for roles. Configs saved before that fix hold names, so unmatched values fall
 * back to a name lookup; re-saving normalizes them to resources.
 */
export const resolveSignupPermissions = (
  permissionResources: string[],
  availablePermissions: IPermission[],
): IPermission[] => {
  const byResource = new Map(
    availablePermissions.map((permission) => [permission.resource, permission]),
  );
  const byName = new Map(availablePermissions.map((permission) => [permission.name, permission]));

  return permissionResources.map(
    (resource) =>
      byResource.get(resource) ?? byName.get(resource) ?? createPermissionStub({ resource }),
  );
};

/** Normalizes saved permission values (resources, or legacy names) to resources. */
export const toSignupPermissionResources = (
  permissionValues: string[],
  availablePermissions: IPermission[],
): string[] =>
  resolveSignupPermissions(permissionValues, availablePermissions).map(
    (permission) => permission.resource,
  );

export const toSignupSettingsFormValues = (
  config: ISettingsSignupConfig,
): SignupSettingsFormValues => ({
  isEmailPasswordSignUpEnabled: config.isEmailPasswordSignUpEnabled,
  isEmailOtpSignUpEnabled: config.isEmailOtpSignUpEnabled,
  defaultRolesForNewUser: config.defaultRolesForNewUser,
  defaultPermissionsForNewUser: config.defaultPermissionsForNewUser,
});

/** New users can sign up, with a password ("Sign Up Enabled") or with an email code, or both. */
export const isAnySignupEnabled = (
  values: Pick<
    SignupSettingsFormValues,
    "isEmailPasswordSignUpEnabled" | "isEmailOtpSignUpEnabled"
  >,
): boolean => values.isEmailPasswordSignUpEnabled || values.isEmailOtpSignUpEnabled;

/**
 * When both sign-up switches are off, roles/permissions must stay at loaded backend values — not
 * in-session edits.
 */
export const applySignupDisabledOverrides = (
  values: SignupSettingsFormValues,
  config: ISettingsSignupConfig,
): SignupSettingsFormValues =>
  isAnySignupEnabled(values)
    ? values
    : {
        ...values,
        defaultRolesForNewUser: config.defaultRolesForNewUser,
        defaultPermissionsForNewUser: config.defaultPermissionsForNewUser,
      };

export const buildSignupSettingsSavePayload = (
  values: SignupSettingsFormValues,
  config: ISettingsSignupConfig,
): ISettingsSaveSignupConfigPayload => {
  const normalized = applySignupDisabledOverrides(values, config);
  // Only "Sign Up Enabled" drives the hosted sign-up flags: email code sign-up alone must not turn
  // on password or SSO sign-up.
  const signUpEnabled = normalized.isEmailPasswordSignUpEnabled;

  return {
    isSignUpEnable: signUpEnabled,
    isEmailPasswordSignUpEnabled: signUpEnabled,
    isSSoSignUpEnabled: signUpEnabled,
    isEmailOtpSignUpEnabled: normalized.isEmailOtpSignUpEnabled,
    defaultRolesForNewUserOnSignUp: normalized.defaultRolesForNewUser,
    defaultPermissionsForNewUserOnSignUp: normalized.defaultPermissionsForNewUser,
  };
};
