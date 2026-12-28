import { DomainAction } from "@/pages/dashboard/components/domain";
import { GRANT_TYPES, SSO_PROVIDERS } from "@blocks-idp/authentication/constants";
import type { IDomainRequest } from "@/models/project.model";

export interface IProject {
  itemId: string;
  createdDate: string;
  lastUpdatedDate: string;
  createdBy: string;
  lastUpdatedBy: string;
  organizationIds: string[];
  tags: string[];
  name: string;
  customDomain: string;
  isProduction: true;
  tenantId: string;
  isCookieEnable: boolean;
  isDomainVerified: boolean;
  cookieDomain: string;
  isDisabled: boolean;
  environment: string;
  tenantGroupId: string;
  tenantSlug: string;
  /** Gates Genesis third-party token trust for this tenant (Phase 1 Project/Get). */
  isThirdPartyJwtEnabled: boolean;
}

export interface IResource {
  name: string;
  link: string;
  resourceId: string;
  createdDate?: string;
  lastUpdatedDate?: string;
  /** Deleted repositories are archived, not removed. Reads never return archived ones. */
  isArchived?: boolean;
}
/**
 * What AddAsset did with the resource: a first import, a rename applied, a previously deleted
 * repository brought back, or nothing to change.
 */
export type AssetMutationStatus = "Added" | "Updated" | "Unchanged" | "Restored";
export interface IProjectGroup {
  tenantGroupId: string;
  projects: IProject[];
}

export interface ICreateProjectPayload {
  name: string;
  isAcceptBlocksTerms: boolean;
  isUseBlocksExclusively: boolean;
  resources: IResource[];
  applicationContexts: {
    environment: string;
    domain: string;
    cookieDomain: string;
  }[];
  tenantGroupId?: string;
}
export interface IGetProjectResponse {
  data: IProject;
  errors: unknown | null;
}

export interface IEnvRepository {
  itemId: string;
  repoName: string;
  repoUrl: string;
  defaultDeploymentUrl: string;
  customDeploymentUrl: string;
  lastDeploymentDate: string;
}

export interface IGetProjectAuthConfig {
  accountLockDurationInMinutes: number;
  certificateValidForNumberOfDays: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  publicCertificatePath: string;
  certificateIssueDate: string;
  refreshTokenValidForNumberMinutes: number;
  allowedGrantTypes: string[];
}
export interface IGetProjectAuthConfigPayload {
  projectId: string;
}
export interface IGetProjectAuthConfigResponse extends IGetProjectAuthConfig {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface ISaveProjectAuthConfigPayload {
  refreshTokenValidForNumberMinutes: number;
  getNumberOfWrongAttemptsToLockTheAccount: number;
  accountLockDurationInMinutes: number;
  projectId: string;
  allowedGrantTypes: string[];
}
export interface ISaveProjectAuthConfigResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface ISavePublicCertificatePayload {
  projectKey: string;
  publicCertificatePassword: string;
  issuer: string;
  audiences: string[];
  publicCertificatePath: string;
  jwksUrl: string;
  providerName: string;
  cookieKey?: string;
}

export interface IValidateCNameProjectPayload {
  projectKey: string;
  cookieDomain: string;
}
export interface IValidateCNameProjectResponse {
  errors: unknown | null;
  isSuccess: boolean;
  isStatusChanged: boolean;
}

export interface IUpdateProjectPayload {
  action: DomainAction;
  application: IDomainRequest;
  applicationDomain?: string;
  /**
   * Also tear down the shared API host under the cookie domain. It serves every
   * application under that domain — in this project and in others — so omitting
   * it (the default) keeps it running. The server ignores it for platform-hosted
   * domains and for anything other than a delete.
   */
  deleteSharedApiHost?: boolean;
}

export interface IUpdateTenantGroupPayload {
  name: string;
  tenantGroupId: string;
}
export interface IUpdateProjectResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
export interface IDisableProjectPayload {
  projectKey: string;
}
export interface IDisableProjectResponse {
  errors: unknown | null;
  isSuccess: boolean;
}
type SsoInfo = {
  provider: SSO_PROVIDERS;
  audience: string;
};

export type LoginOption = {
  allowedGrantTypes: GRANT_TYPES[];
  ssoInfo: SsoInfo[];
};
export type IGetProjectLoginOptionResponse = LoginOption;

// Data Migration interfaces
/** One feature (area) picked in the wizard, with that feature group's switches. */
export interface IMigrationAreaSelection {
  area: string;
  updateExisting: boolean;
  copySecrets: boolean;
}

export interface IMigrationRequest {
  projectKey: string;
  targetedProjectKey: string;
  tenantGroupId: string;
  areas: IMigrationAreaSelection[];
}

export interface IMigrationReviewIssue {
  name: string;
  code: string;
  values?: Record<string, unknown> | null;
}

/** What Migration/Review would do to one feature. `reasonCode` is set when it could not be reviewed. */
export interface IMigrationAreaReview {
  area: string;
  new: number;
  update: number;
  unchanged: number;
  blocked: number;
  issues: IMigrationReviewIssue[];
  reasonCode?: string | null;
}

/** POST Migration/Review: refused (isSuccess false, with errors) or the review of each chosen feature. */
export interface IMigrationReviewResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
  areas?: IMigrationAreaReview[] | null;
}

export interface IMigrationInitiateResponse {
  verificationId: string;
  isSuccess: boolean;
  errors?: unknown;
}

export interface IVerifyMigrationRequest {
  verificationId: string;
  verificationCode: string;
  /**
   * The project group being migrated. Carried so the second step of the wizard is guarded by
   * the same grant as the first — a verification id alone tells the server nothing about which
   * project the call is about.
   */
  tenantGroupId: string;
}

export interface IMigrationVerificationResponse {
  isValid: boolean;
  isSuccess: boolean;
  errors: unknown | null;
}

/**
 * One tracker per migration. Besides these fields it carries one status object per service
 * ({ isCompleted, errorMessage, ... }); a service that failed keeps isCompleted false with an
 * errorMessage.
 */
export type IMigrationStatusResponse = Array<{
  targetedProjectKey: string;
  createdDate?: string;
}>;

export type MigrationRunStatus = "Queued" | "Running" | "Done" | "Failed";

export interface IMigrationStepProblem {
  name: string;
  outcome: string;
  reasonCode?: string | null;
  values?: Record<string, unknown> | null;
}

export interface IMigrationStep {
  area: string;
  status: string;
  jobId?: string | null;
  reasonCode?: string | null;
  created: number;
  updated: number;
  skipped: number;
  failed: number;
  problems: IMigrationStepProblem[];
  finishedAt?: string | null;
}

/** One migration run from Migration/GetMigrations (newest first). */
export interface IMigrationRun {
  id: string;
  tenantGroupId: string;
  projectKey: string;
  targetedProjectKey: string;
  createdBy?: string | null;
  createdDate: string;
  status: MigrationRunStatus;
  steps: IMigrationStep[];
}

export type IGetMigrationsResponse = IMigrationRun[];

export interface IGetPublicCertificateResponse {
  issuer: string;
  audiences: string[];
  publicCertificatePath: string;
  jwksUrl: string;
  cookieKey: string | null;
  isConfigured: boolean;
  providerName: string | null;
}

export interface ISubscription {
  resource: string;
  resourceType: string | null;
  limit: number;
  usage: number;
  lifetime: string;
  isActive: boolean;
  enableAutoRenew: boolean;
  tenantId: string;
  type: string;
  itemId: string;
  createdDate: string;
  lastUpdatedDate: string;
  createdBy: string;
  language: string;
  lastUpdatedBy: string;
  organizationIds: string[];
  tags: string[];
}

export interface IGetSubscriptionUsageResponse {
  subscriptions: ISubscription[];
  errors: unknown | null;
  isSuccess: boolean;
}
