import { http } from "@/lib/http/http-client";

const PLATFORM_ADMIN_SUBPATH = "/api/os/PlatformAdmin";
const PLATFORM_ADMIN_TENANTS_SUBPATH = "/api/os/PlatformAdminTenants";
const PLATFORM_ADMIN_CERTIFICATES_SUBPATH = "/api/os/PlatformAdminCertificates";

export const PLATFORM_ADMIN_ENDPOINTS = {
  /** Whether the caller is a platform admin. Any signed-in caller may ask; it only shapes the UI. */
  ME: `${PLATFORM_ADMIN_SUBPATH}/Me`,
  /** Every tenant of the platform, one page at a time. Platform admin only. */
  TENANTS: `${PLATFORM_ADMIN_TENANTS_SUBPATH}/List`,
  /** Issues a tenant a new token signing certificate. Platform admin only. */
  RENEW_CERTIFICATE: `${PLATFORM_ADMIN_CERTIFICATES_SUBPATH}/Renew`,
} as const;

export interface IPlatformAdminAccessResponse {
  isSuccess: boolean;
  isPlatformAdmin: boolean;
  canReadTenants: boolean;
  canRenewCertificates?: boolean;
}

export interface IPlatformTenant {
  tenantId: string;
  name?: string | null;
  environment?: string | null;
  tenantGroupId?: string | null;
  isDisabled: boolean;
  isRootTenant: boolean;
  domains: string[];
  createdDate?: string | null;
  createdBy?: string | null;
  certificateIssuedAt?: string | null;
  certificateExpiresAt?: string | null;
  /** Whole UTC days until the certificate expires; negative once expired. */
  certificateDaysRemaining?: number | null;
}

export type PlatformTenantSortBy = "CreatedDate" | "CertificateExpiry";

export interface IGetPlatformTenantsQuery {
  /** 0-based. */
  page: number;
  pageSize: number;
  search?: string;
  environment?: string;
  isDisabled?: boolean;
  /** Server default: CreatedDate. */
  sortBy?: PlatformTenantSortBy;
  /** Server default: true. Tenants without a known expiry are always last. */
  descending?: boolean;
}

export interface IGetPlatformTenantsResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
  tenants: IPlatformTenant[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export const toTenantsQueryString = (query: IGetPlatformTenantsQuery): string => {
  const params = new URLSearchParams({
    page: String(query.page),
    pageSize: String(query.pageSize),
  });
  const search = query.search?.trim();
  if (search) params.set("search", search);
  const environment = query.environment?.trim();
  if (environment) params.set("environment", environment);
  if (query.isDisabled !== undefined) params.set("isDisabled", String(query.isDisabled));
  if (query.sortBy) params.set("sortBy", query.sortBy);
  if (query.descending !== undefined) params.set("descending", String(query.descending));
  return params.toString();
};

export interface IRenewTenantCertificateResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
  tenantId: string;
  certificateIssuedAt?: string | null;
  certificateExpiresAt?: string | null;
  certificateDaysRemaining?: number | null;
}

export class PlatformAdminService {
  /**
   * Shapes the UI and nothing more: every platform admin endpoint re-checks the caller on the
   * server, so a response tampered with in the browser buys nothing.
   */
  getAccess(): Promise<IPlatformAdminAccessResponse> {
    return http.get(PLATFORM_ADMIN_ENDPOINTS.ME);
  }

  getTenants(query: IGetPlatformTenantsQuery): Promise<IGetPlatformTenantsResponse> {
    return http.get(`${PLATFORM_ADMIN_ENDPOINTS.TENANTS}?${toTenantsQueryString(query)}`);
  }

  renewCertificate(tenantId: string): Promise<IRenewTenantCertificateResponse> {
    return http.post(PLATFORM_ADMIN_ENDPOINTS.RENEW_CERTIFICATE, { tenantId });
  }
}

export const platformAdminService = new PlatformAdminService();
