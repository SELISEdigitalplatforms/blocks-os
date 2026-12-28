import type {
  SaveThirdPartyJwtProviderPayload,
  ThirdPartyJwtProvider,
} from "../models/third-party-jwt-provider.model";
import { http } from "@/lib/http/http-client";
import { IValidateCnameProjectPayload } from "@/models/project.model";
import type { IDomainSetupGuideResponse } from "@/models/domain-setup.model";
import type {
  IDomainCertificatesResponse,
  IRecheckCertificatesPayload,
} from "@/models/domain-certificate.model";
import {
  CLOUD_BUILD_ENDPOINTS,
  DOMAIN_ENDPOINTS,
  MIGRATION_ENDPOINTS,
  PROJECT_ENDPOINTS,
  SUBSCRIPTION_ENDPOINTS,
} from "@blocks-identifier/constants/endpoint.constant";
import {
  ICreateProjectPayload,
  IDisableProjectPayload,
  IDisableProjectResponse,
  AssetMutationStatus,
  IEnvRepository,
  IGetProjectResponse,
  IGetPublicCertificateResponse,
  IGetSubscriptionUsageResponse,
  IMigrationInitiateResponse,
  IGetMigrationsResponse,
  IMigrationRequest,
  IMigrationAreaReview,
  IMigrationReviewResponse,
  IMigrationStatusResponse,
  IMigrationVerificationResponse,
  IProjectGroup,
  IResource,
  ISavePublicCertificatePayload,
  IUpdateProjectPayload,
  IUpdateProjectResponse,
  IUpdateTenantGroupPayload,
  IValidateCNameProjectResponse,
  IVerifyMigrationRequest,
} from "@blocks-identifier/models/project.model";
import {
  JwtClaimPayload,
  JwtClaimResponse,
} from "@blocks-idp/authentication/models/jwt.claim.model";
import { tStatic } from "@seliseblocks/genesis-os";

const KEY_INVALID_PROVIDE_A_VALID_JWKS = "PROJECT_SERVICE.INVALID_PROVIDE_A_VALID_JWKS";

const I18N_MODULE = "os.identifier";

export class ProjectService {
  getProjects(page: number, pageSize: number, tenantGroupId: string): Promise<IProjectGroup[]> {
    const url = `${PROJECT_ENDPOINTS.GETS}?page=${page}&pageSize=${pageSize}&tenantGroupId=${tenantGroupId}`;
    return http.get(url);
  }

  // The endpoint binds a BaseGetsRequest: Page/PageSize at the root and the free-text term
  // under Filter.Search, which matches either the repository name or its link. totalCount
  // counts the filtered set, not the page.
  getAssets(
    tenantGroupId: string,
    page: number = 0,
    pageSize: number = 12,
    search: string = "",
  ): Promise<{
    assets: {
      resources: IResource[];
      tenantGroupId: string;
      createdDate: string;
      itemId: string;
    };
    totalCount: number;
    errors: unknown | null;
    isSuccess: boolean;
  }> {
    const query = new URLSearchParams({
      TenantGroupId: tenantGroupId,
      Page: String(page),
      PageSize: String(pageSize),
    });
    if (search.trim()) query.set("Filter.Search", search.trim());

    return http.get(`${PROJECT_ENDPOINTS.GET_ASSET}?${query.toString()}`);
  }

  addAssets(payload: { tenantGroupId: string; resource: IResource }): Promise<{
    errors: unknown | null;
    isSuccess: boolean;
    status: AssetMutationStatus;
  }> {
    return http.post(PROJECT_ENDPOINTS.ADD_ASSET, payload);
  }

  // Archives the repository rather than erasing it, so adding the same one again restores it.
  deleteAsset(payload: { tenantGroupId: string; resourceId: string }): Promise<{
    errors: unknown | null;
    isSuccess: boolean;
  }> {
    return http.post(PROJECT_ENDPOINTS.DELETE_ASSET, payload);
  }

  getEnvRepositories(): Promise<{
    data: IEnvRepository[];
    errors: unknown | null;
    isSuccess: boolean;
  }> {
    const url = `${CLOUD_BUILD_ENDPOINTS.REPOS_LIST}`;
    return http.get(url, undefined, { absoluteUrl: true });
  }

  /**
   * Saves repositories' custom domains. `customDeploymentDomains` is the full ordered list (the first
   * is the primary; `[]` removes them all) and takes precedence; the single `customDeploymentDomain`
   * replaces only the primary. A refusal answers `isSuccess: false` with `errors` keyed by host, or by
   * `repoWithDomains`, and saves nothing.
   */
  repoUpdate(payload: {
    projectKey: string;
    projectEnv: string;
    repoWithDomains: {
      repoId: string;
      repoUrl: string;
      customDeploymentDomain?: string;
      customDeploymentDomains?: string[];
    }[];
  }): Promise<{
    errors: unknown | null;
    isSuccess: boolean;
    message?: string | null;
    statusCode?: number;
  }> {
    return http.post(CLOUD_BUILD_ENDPOINTS.REPO_UPDATE, payload, undefined, {
      absoluteUrl: true,
    });
  }

  // Resolves the project from the caller's auth context — there is no
  // parameter to pass; the token's tenant selects the project.
  getProject(): Promise<IGetProjectResponse> {
    return http.get(PROJECT_ENDPOINTS.GET);
  }

  createProject(payload: ICreateProjectPayload): Promise<{
    isSuccess: boolean;
    errors: Record<string, string | string[]>;
    tenantGroupId: string;
  }> {
    return http.post(PROJECT_ENDPOINTS.CREATE, payload);
  }

  validateCNameProject(
    payload: IValidateCnameProjectPayload,
  ): Promise<IValidateCNameProjectResponse> {
    return http.post(DOMAIN_ENDPOINTS.CONFIGURE, payload);
  }

  getDomainSetupGuide(): Promise<IDomainSetupGuideResponse> {
    return http.get(DOMAIN_ENDPOINTS.SETUP_GUIDE);
  }

  getDomainCertificates(): Promise<IDomainCertificatesResponse> {
    return http.get(DOMAIN_ENDPOINTS.CERTIFICATES);
  }

  recheckDomainCertificates(
    payload: IRecheckCertificatesPayload,
  ): Promise<IDomainCertificatesResponse> {
    return http.post(DOMAIN_ENDPOINTS.RECHECK_CERTIFICATES, payload);
  }

  // Server-sent events: `step` updates while the setup runs, then one `result`
  configureDomainStream(
    payload: IValidateCnameProjectPayload,
    signal?: AbortSignal,
  ): Promise<ReadableStream<Uint8Array>> {
    return http.stream(
      DOMAIN_ENDPOINTS.CONFIGURE_STREAM,
      payload,
      { Accept: "text/event-stream" },
      { signal },
    );
  }

  updateProject(payload: IUpdateProjectPayload): Promise<IUpdateProjectResponse> {
    return http.post(PROJECT_ENDPOINTS.UPDATE_PROJECT, payload);
  }

  updateTenantGroup(payload: IUpdateTenantGroupPayload): Promise<IUpdateProjectResponse> {
    return http.post(PROJECT_ENDPOINTS.UPDATE_PROJECT_GROUP, payload);
  }
  disableProject(payload: IDisableProjectPayload): Promise<IDisableProjectResponse> {
    return http.post(PROJECT_ENDPOINTS.DISABLE, payload);
  }

  // Data Migration Methods
  /** The review of each chosen feature; a refused request (isSuccess false) throws its first error. */
  async reviewMigration(payload: IMigrationRequest): Promise<IMigrationAreaReview[]> {
    const response: IMigrationReviewResponse = await http.post(
      MIGRATION_ENDPOINTS.REVIEW,
      payload,
      undefined,
      { absoluteUrl: true },
    );
    if (!response?.isSuccess) {
      throw new Error(Object.values(response?.errors ?? {})[0] ?? "Review failed");
    }
    return response.areas ?? [];
  }

  initiateMigration(payload: IMigrationRequest): Promise<IMigrationInitiateResponse> {
    return http.post(MIGRATION_ENDPOINTS.MIGRATE, payload, undefined, { absoluteUrl: true });
  }

  verifyMigration(payload: IVerifyMigrationRequest): Promise<IMigrationVerificationResponse> {
    return http.post(MIGRATION_ENDPOINTS.VERIFY, payload, undefined, { absoluteUrl: true });
  }

  getMigrationStatus(tenantGroupId: string): Promise<IMigrationStatusResponse> {
    const url = `${MIGRATION_ENDPOINTS.GET_STATUS}?tenantGroupId=${tenantGroupId}`;
    return http.get(url, undefined, { absoluteUrl: true });
  }

  getMigrations(tenantGroupId: string): Promise<IGetMigrationsResponse> {
    const url = `${MIGRATION_ENDPOINTS.GET_MIGRATIONS}?tenantGroupId=${encodeURIComponent(tenantGroupId)}`;
    return http.get(url, undefined, { absoluteUrl: true });
  }

  savePublicCertificate(payload: ISavePublicCertificatePayload): Promise<IUpdateProjectResponse> {
    return http.post(PROJECT_ENDPOINTS.UPDATE_TOKEN_VALIDATION, payload);
  }

  getPublicCertificateInformation(): Promise<IGetPublicCertificateResponse | null> {
    const url = `${PROJECT_ENDPOINTS.GET_TOKEN_VALIDATION}`;
    return http.get<IGetPublicCertificateResponse | null>(url);
  }

  async validateJwksUrl(url: string): Promise<{
    isValid: boolean;
    error?: string;
    data?: unknown;
  }> {
    try {
      const response = await fetch(url, {
        method: "GET",
        headers: {
          "Content-Type": "application/json",
        },
      });

      if (!response.ok) {
        // invalid
        // HTTP error
        return {
          isValid: false,
          error: tStatic(I18N_MODULE, KEY_INVALID_PROVIDE_A_VALID_JWKS),
        };
      }

      const contentType = response.headers.get("content-type");
      if (!contentType?.includes("application/json")) {
        // invalid
        // Response is not JSON
        return {
          isValid: false,
          error: tStatic(I18N_MODULE, KEY_INVALID_PROVIDE_A_VALID_JWKS),
        };
      }

      const json = await response.json();

      // Structure validation
      if (!json.keys || !Array.isArray(json.keys) || json.keys.length === 0) {
        // invalid
        // Missing or invalid 'keys' array in JWKS
        return {
          isValid: false,
          error: tStatic(I18N_MODULE, KEY_INVALID_PROVIDE_A_VALID_JWKS),
        };
      }

      return { isValid: true, data: json };
    } catch (error) {
      console.error("JWKS URL Validation Error:", error);
      return {
        isValid: false,
        error: tStatic(I18N_MODULE, KEY_INVALID_PROVIDE_A_VALID_JWKS),
      };
    }
  }

  getJwtClaim(): Promise<JwtClaimResponse> {
    return http.get(PROJECT_ENDPOINTS.GET_JWT_CLAIMS);
  }

  /** Never carries a signing secret — only whether one is stored. */
  getThirdPartyJwtProviders(): Promise<ThirdPartyJwtProvider[]> {
    return http.get(PROJECT_ENDPOINTS.GET_THIRD_PARTY_JWT_PROVIDERS);
  }

  saveThirdPartyJwtProvider(
    payload: SaveThirdPartyJwtProviderPayload,
  ): Promise<{ isSuccess: boolean; itemId: string; errors: Record<string, string> | null }> {
    return http.post(PROJECT_ENDPOINTS.SAVE_THIRD_PARTY_JWT_PROVIDER, payload);
  }

  deleteThirdPartyJwtProvider(
    itemId: string,
  ): Promise<{ isSuccess: boolean; errors: Record<string, string> | null }> {
    return http.post(PROJECT_ENDPOINTS.DELETE_THIRD_PARTY_JWT_PROVIDER, { itemId });
  }

  updateThirdPartyJwtEnabled(
    isEnabled: boolean,
  ): Promise<{ isSuccess: boolean; errors: Record<string, string> | null }> {
    return http.post(PROJECT_ENDPOINTS.UPDATE_THIRD_PARTY_JWT_ENABLED, { isEnabled });
  }

  addJwtClaim(payload: JwtClaimPayload): Promise<{
    errors: unknown | null;
    isSuccess: boolean;
  }> {
    return http.post(PROJECT_ENDPOINTS.SAVE_JWT_CLAIMS, payload);
  }

  getSubscriptionUsage(projectKey: string): Promise<IGetSubscriptionUsageResponse> {
    return http.get(`${SUBSCRIPTION_ENDPOINTS.GETS}?projectKey=${projectKey}`);
  }
}

export const projectService = new ProjectService();
