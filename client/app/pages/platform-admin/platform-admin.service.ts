import { http } from "@/lib/http/http-client";

const PLATFORM_ADMIN_SUBPATH = "/api/os/PlatformAdmin";
const PLATFORM_ADMIN_TENANTS_SUBPATH = "/api/os/PlatformAdminTenants";

export const PLATFORM_ADMIN_ENDPOINTS = {
  /** Whether the caller is a platform admin. Any signed-in caller may ask; it only shapes the UI. */
  ME: `${PLATFORM_ADMIN_SUBPATH}/Me`,
  /** Every tenant of the platform, one page at a time. Platform admin only. */
  TENANTS: `${PLATFORM_ADMIN_TENANTS_SUBPATH}/List`,
} as const;

export interface IPlatformAdminAccessResponse {
  isSuccess: boolean;
  isPlatformAdmin: boolean;
  canReadTenants: boolean;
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
}

export interface IGetPlatformTenantsQuery {
  /** 0-based. */
  page: number;
  pageSize: number;
  search?: string;
  environment?: string;
  isDisabled?: boolean;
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
  return params.toString();
};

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
}

export const platformAdminService = new PlatformAdminService();
