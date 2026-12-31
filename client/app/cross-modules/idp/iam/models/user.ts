import { tStatic } from "@seliseblocks/genesis-os";
import { IPermission } from "./permission";
import { IRole } from "./role";

const I18N_MODULE = "os.idp.iam";

/** An org's access attributes: attribute name to its values (`Auth.Attributes.<name>` in policies). */
export type AccessAttributes = Record<string, string[]>;

/**
 * Free-form user attributes. Only `access` is read by the console: organization id, then
 * attribute name, then values. Other keys belong to other features and are carried untouched.
 */
export interface UserAttributes {
  access?: Record<string, AccessAttributes>;
  [key: string]: unknown;
}

export interface User {
  itemId: string;
  createdDate: string;
  lastUpdatedDate: string;
  language: string;
  salutation: string;
  firstName: string;
  lastName: string;
  email: string;
  userName: string;
  phoneNumber: string;
  organizationIds: string[];
  lastUsedOrganizationId: string | null;
  roles: Record<string, string[]>;
  permissions: Record<string, string[]>;
  active: boolean;
  lockoutUntilUtc: string | null;
  isLockedOut: boolean;
  /** IAM's derived lifecycle state; read it through `resolveUserAccountState`. */
  accountState?: string;
  status: number;
  statusReason: string | null;
  deactivatedAtUtc: string | null;
  /** Legacy misspelled flag still present on some API records; prefer `isVerified`. */
  isVarified?: boolean;
  isVerified: boolean;
  emailVerifiedAtUtc: string | null;
  phoneVerifiedAtUtc: string | null;
  profileImageUrl: string;
  profileImageId: string;
  mfaEnabled: boolean;
  isMfaVerified: boolean;
  userMfaType: number;
  lastLoggedInTime: string;
  lastLoggedInDeviceInfo: string;
  logInCount: number;
  firstLoggedInTime: string;
  provisioningSource: number;
  externalIdentities: unknown[];
  userCreationType: number;
  department: string | null;
  employeeId: string | null;
  isMultiOrgEnabled: boolean;
  organizations: IMembership[];
  OrganizationsRoles?: Record<string, string[]>;
  OrganizationsPermissions?: Record<string, string[]>;
  attributes?: UserAttributes;
}

export interface IMembership {
  organizationId: string;
  roles: string[];
  permissions: string[];
}
export interface IGetUsersPayload {
  page: number;
  pageSize: number;
  query?: string;
  sort?: {
    property: string;
    isDescending: boolean;
  };
  filter?: {
    email: string;
    name: string;
    userIds?: string[];
    status?: { active?: boolean; inactive?: boolean };
    /** Users in ANY of these states; see USER_ACCOUNT_STATE_FILTER_OPTIONS. */
    accountStates?: string[];
    mfa?: { enabled?: boolean; disabled?: boolean };
    joinedOn?: string;
    lastLogin?: string;
    lastUpdatedDate?: string;
    organizationIds?: string[];
    roles?: string[];
  };
  projectKey: string;
}
/**
 * Who a bulk role change applies to. Exactly one form is sent.
 *
 * The filter form carries the same shape the user list already posts, so the set
 * the operator saw on screen and the set the server acts on are computed from one
 * input rather than enumerated client-side and re-resolved server-side.
 */
export type IBulkRoleTarget =
  | { userIds: string[]; filter?: never }
  | { filter: NonNullable<IGetUsersPayload["filter"]>; userIds?: never };

/**
 * A role delta inside ONE organization: roles are stored per organization
 * (`User.roles` is `Record<organizationId, string[]>`), so a change has no meaning
 * without one. Add and remove rather than replace, so a bulk caller never has to
 * know what each target already holds.
 */
export interface IBulkRoleChangePayload {
  organizationId: string;
  addRoles: string[];
  removeRoles: string[];
  target: IBulkRoleTarget;
}

/** Dry run. `matchedCount === affectedCount + unchangedCount`; there is no skip category. */
export interface IBulkRolePreviewResponse {
  errors: unknown;
  isSuccess: boolean;
  matchedCount: number;
  affectedCount: number;
  unchangedCount: number;
}

/** Accepted and queued, not applied. `batchId` correlates worker logs; it is not pollable. */
export interface IBulkRoleSubmitResponse {
  errors: unknown;
  isSuccess: boolean;
  batchId: string;
  matchedCount: number;
}

export interface IGetUsersResponse {
  errors: unknown;
  data: User[];
  totalCount: number;
}

export interface IGetUserByIdPayload {
  id: string;
  projectKey: string;
}
export interface IGetUserByIdResponse {
  data: User | null;
  errors: unknown;
}

export interface ICreateUserPayload {
  email: string;
  firstName: string;
  lastName: string;
  userPassType: number;
  userCreationType: number;
  platform: string;
  projectKey?: string;
  organizationId?: string;
  organizationIds?: string[];
  /** Server default is true. Only used when the email already has an account. */
  notifyUser?: boolean;
}
export interface ICreateUserResponse {
  errors: unknown;
  isSuccess: boolean;
  itemId: string | null;
}

export interface IUpdateUserPayload {
  itemId: string;
  projectKey?: string;
  firstName?: string;
  lastName?: string;
  email?: string;
  userName?: string;
  language?: string;
  organizationIds?: string[];
  roles?: string[] | Record<string, string[]>;
  permissions?: string[] | Record<string, string[]>;
  active?: boolean;
  status?: number;
  isVerified?: boolean;
  mfaEnabled?: boolean;
  isMfaVerified?: boolean;
  userMfaType?: number;
  provisioningSource?: number;
  externalIdentities?: unknown[];
  userCreationType?: number;
  isMultiOrgEnabled?: boolean;
  organizations?: string[] | IMembership[];
  profileImageId?: string | null;
  profileImageUrl?: string | null;
  /** The whole attributes object: the update replaces it, so keep the keys you did not change. */
  attributes?: UserAttributes;
}

export interface IUpdateUserResponse {
  errors: unknown;
  isSuccess: boolean;
  itemId: string | null;
}

export interface ISaveRolesAndPermissionsPayload {
  userId: string;
  roles?: string[];
  permissions?: string[];
  projectKey: string;
}
export interface ISaveRolesAndPermissionsResponse {
  errors: unknown | null;
  isSuccess: boolean;
  itemId: string;
}
export interface IUpdateUserAccessControlPayload {
  userId: string;
  roles: string[];
  permissions: string[];
  organizationId: string;
  /** Server default is true. Mails only when this adds the user to the organization. */
  notifyUser?: boolean;
}
export interface IUpdateUserAccessControlResponse {
  errors: unknown | null;
  isSuccess: boolean;
}

export interface IRevokeAccessPayload {
  userId: string;
  organizationId: string;
  /** Server default is true. Mails only when the user was a member. */
  notifyUser?: boolean;
}

export interface IRevokeAccessResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface IGetSessionPayload {
  page: number;
  pageSize: number;
  filter: { UserId: string };
  projectKey: string;
}
export interface IGetHistoriesPayload {
  page: number;
  pageSize: number;
  filter: { UserId: string };
  projectKey: string;
}

export interface IGetUserRolesPayload {
  userId: string;
}
export interface IGetUserRolesResponse {
  totalCount: number;
  data: IRole[];
  errors: unknown | null;
}

export interface IGetUserPermissionsPayload {
  userId: string;
}
export interface IGetUserPermissionsResponse {
  errors: unknown | null;
  totalCount: number;
  data: IPermission[];
}

export interface UserDetailsDevicesData {
  site: string;
  device: string;
  noRefreshTokens: string | number;
  lastAccessOn: string;
}

export interface UserDetailsHistoryData {
  event: string;
  time: string;
  site: string | number;
  accessFrom: UserAccessFromData;
}

export interface UserAccessFromData {
  ip: string;
  location: string;
}

// Interface for the data we pass to the InviteUser modal
export interface EditUserData {
  itemId: string;
  firstName: string;
  lastName: string | null;
  email: string;
  phoneNumber: string | null;
  salutation: string;
}

interface DeviceInformation {
  Browser: string;
  OS: string;
  Device: string;
  Brand: string;
  Model: string;
}

export interface IHistories {
  _id: string;
  CreatedDate: string;
  LastUpdatedDate: string;
  CreatedBy: string;
  LastUpdatedBy: string;
  OrganizationIds: string[];
  Tags: string[];
  Event: string;
  ActionBy: string;
  IpAddresses: string;
  DeviceInformation: DeviceInformation;
}

export interface IHistoriesResponse {
  totalCount: number;
  data: IHistories[];
  errors: unknown;
}

export interface IDeviceSession {
  RefreshToken: string;
  TenantId: string;
  IssuedUtc: Date;
  ExpiresUtc: Date;
  UserId: string;
  IpAddresses: string;
  DeviceInformation: DeviceInformation;
  CreateDate: Date;
  UpdateDate: Date;
  IsActive: boolean;
  _id: string;
}

export interface IDeviceSessionResponse {
  totalCount: number;
  data: IDeviceSession[];
  errors: unknown;
}

export const status = [
  {
    value: "Active",
    get label() {
      return tStatic(I18N_MODULE, "USER.STATUS_ACTIVE");
    },
  },
  {
    value: "Inactive",
    get label() {
      return tStatic(I18N_MODULE, "USER.STATUS_INACTIVE");
    },
  },
  {
    value: "Verified",
    get label() {
      return tStatic(I18N_MODULE, "USER.STATUS_VERIFIED");
    },
  },
];

export interface IAccountActivationPayload {
  code: string;
  firstname: string;
  lastname: string;
  password: string;
  captchaCode?: string;
  mailPurpose?: string;
  preventPostEvent: boolean;
  projectKey: string;
}

export interface IAccountActivationResponse {
  errors: unknown | null;
  isSuccess: boolean;
}

export interface IAccountResendActivationPayload {
  userId: string;
  // mailPurpose: string;
  projectKey?: string;
  tenantId?: string;
}
export interface IAccountResendActivationResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface IAdminResetPasswordPayload {
  userId: string;
}
export interface IDeactivateUserPayload {
  userId: string;
}
export interface IActivateUserByAdminPayload {
  userId: string;
  /** Trimmed, 3 to 500 characters. IAM stores it with the activity event. */
  reason: string;
}
/** IAM's answer to deactivate and activate. */
export interface IUserStatusChangeResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
  itemId?: string | null;
}
export interface IAccountRecoverPayload {
  email: string;
  captchaCode?: string;
  mailPurpose?: string;
  projectKey?: string;
  tenantId?: string;
}
export interface IAccountRecoverResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface IAccountResetPasswordPayload {
  code: string;
  password: string;
  captchaCode?: string;
  logoutFromAllDevices: boolean;
  projectKey: string;
}
export interface IAccountResetPasswordResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface IActivationCodeValidationPayload {
  activationCode: string;
  projectKey: string;
}

export interface IActivationCodeExpirationResponse {
  errors: unknown | null;
  isSuccess: boolean;
  userId: string;
  /**
   * Distinguishes an already-activated account from a genuinely invalid/expired code so the activation
   * page can point the user to sign in. Optional for backward compatibility with responses that predate it.
   */
  status?: "valid" | "expired" | "invalid" | "already_activated";
  isAlreadyActive?: boolean;
}

export interface ISaveSignUpSettingPayload {
  isSignUpEnable: boolean;
  isEmailPasswordSignUpEnabled: boolean;
  isSSoSignUpEnabled: boolean;
  /** Email code (OTP) sign-up. Required, so no save leaves it to chance. */
  isEmailOtpSignUpEnabled: boolean;
  defaultRolesForNewUserOnSignUp?: string[];
  defaultPermissionsForNewUserOnSignUp?: string[];
  projectKey?: string;
  itemId?: string;
}

export interface ISaveSignUpSettingResponse {
  errors: unknown;
  isSuccess: boolean;
  itemId: string;
}

export interface IGetSignUpSettingPayload {
  projectKey?: string;
}

export interface IGetSignUpSettingResponse {
  itemId: string;
  createdDate: string;
  lastUpdatedDate: string;
  createdBy: string;
  language: string;
  lastUpdatedBy: string;
  organizationIds: string[];
  tags: string[];
  isSignUpEnable: boolean;
  isEmailPasswordSignUpEnabled: boolean;
  isSSoSignUpEnabled: boolean;
  /** Email code (OTP) sign-up; not part of `isSignUpEnable`. */
  isEmailOtpSignUpEnabled: boolean;
  defaultRolesForNewUser?: string[];
  defaultPermissionsForNewUser?: string[];
}
