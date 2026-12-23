import { http } from "@/lib/http/http-client";
import type {
  IPlatformBannerDetails,
  PlatformBannerType,
} from "@/components/platform-banner/platform-banner.types";

const PLATFORM_ADMIN_SUBPATH = "/api/os/PlatformAdmin";
const PLATFORM_ADMIN_TENANTS_SUBPATH = "/api/os/PlatformAdminTenants";
const PLATFORM_ADMIN_CERTIFICATES_SUBPATH = "/api/os/PlatformAdminCertificates";
const PLATFORM_ADMIN_BANNERS_SUBPATH = "/api/os/PlatformAdminBanners";

export const PLATFORM_ADMIN_ENDPOINTS = {
  /** Whether the caller is a platform admin. Any signed-in caller may ask; it only shapes the UI. */
  ME: `${PLATFORM_ADMIN_SUBPATH}/Me`,
  /** Every tenant of the platform, one page at a time. Platform admin only. */
  TENANTS: `${PLATFORM_ADMIN_TENANTS_SUBPATH}/List`,
  /** Issues a tenant a new token signing certificate. Platform admin only. */
  RENEW_CERTIFICATE: `${PLATFORM_ADMIN_CERTIFICATES_SUBPATH}/Renew`,
  /** The banners in list order, without their details content. Platform admin with manage-banners only. */
  BANNERS_LIST: `${PLATFORM_ADMIN_BANNERS_SUBPATH}/List`,
  /** One banner with every field. */
  BANNERS_GET: `${PLATFORM_ADMIN_BANNERS_SUBPATH}/Get`,
  /** Creates a banner (no id; it goes to the top) or updates one (its id and the version read). */
  BANNERS_SAVE: `${PLATFORM_ADMIN_BANNERS_SUBPATH}/Save`,
  BANNERS_DELETE: `${PLATFORM_ADMIN_BANNERS_SUBPATH}/Delete`,
  /** Every banner's id once, in the new order. */
  BANNERS_REORDER: `${PLATFORM_ADMIN_BANNERS_SUBPATH}/Reorder`,
} as const;

export interface IPlatformAdminAccessResponse {
  isSuccess: boolean;
  isPlatformAdmin: boolean;
  canReadTenants: boolean;
  canRenewCertificates?: boolean;
  canManageBanners?: boolean;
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

/** Computed by the server at request time: Off, else Ended, else Scheduled, else Live. */
export type PlatformBannerStatus = "Live" | "Scheduled" | "Ended" | "Off";

/** One row of the banner list. No details link text, title or content. */
export interface IPlatformBannerListItem {
  id: string;
  name: string;
  message: string;
  type: PlatformBannerType;
  isClosable: boolean;
  reopenAfterHours?: number | null;
  allApps: boolean;
  apps: string[];
  /** UTC ISO 8601; null: as soon as it is on. */
  startsAt?: string | null;
  /** UTC ISO 8601; null: until it is turned off. */
  endsAt?: string | null;
  isEnabled: boolean;
  hasDetails: boolean;
  autoOpen: boolean;
  order: number;
  version: number;
  status: PlatformBannerStatus;
  lastUpdatedDate?: string | null;
}

export interface IGetPlatformBannersResponse {
  isSuccess: boolean;
  totalCount: number;
  banners: IPlatformBannerListItem[];
}

/** A banner with every field, as `Get` and `Save` return it. */
export interface IPlatformBannerDetail {
  id: string;
  name: string;
  message: string;
  type: PlatformBannerType;
  isClosable: boolean;
  reopenAfterHours?: number | null;
  allApps: boolean;
  apps: string[];
  startsAt?: string | null;
  endsAt?: string | null;
  isEnabled: boolean;
  details?: IPlatformBannerDetails | null;
  order: number;
  version: number;
  status: PlatformBannerStatus;
  createdDate?: string | null;
  lastUpdatedDate?: string | null;
}

export interface IPlatformBannerResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
  banner: IPlatformBannerDetail;
}

/** Create when `id` is null, else update with the version read. Dates are UTC ISO 8601. */
export interface ISavePlatformBannerRequest {
  id: string | null;
  version: number | null;
  name: string;
  message: string;
  type: PlatformBannerType;
  isClosable: boolean;
  /** 1 to 720; null: a closed banner stays closed until it is edited. */
  reopenAfterHours: number | null;
  allApps: boolean;
  apps: string[];
  startsAt: string | null;
  endsAt: string | null;
  isEnabled: boolean;
  details: IPlatformBannerDetails | null;
}

export interface IPlatformBannerActionResponse {
  isSuccess: boolean;
  errors?: Record<string, string> | null;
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

  getBanners(): Promise<IGetPlatformBannersResponse> {
    return http.get(PLATFORM_ADMIN_ENDPOINTS.BANNERS_LIST);
  }

  getBanner(id: string): Promise<IPlatformBannerResponse> {
    return http.get(`${PLATFORM_ADMIN_ENDPOINTS.BANNERS_GET}?id=${encodeURIComponent(id)}`);
  }

  saveBanner(request: ISavePlatformBannerRequest): Promise<IPlatformBannerResponse> {
    return http.post(PLATFORM_ADMIN_ENDPOINTS.BANNERS_SAVE, request);
  }

  deleteBanner(id: string): Promise<IPlatformBannerActionResponse> {
    return http.delete(`${PLATFORM_ADMIN_ENDPOINTS.BANNERS_DELETE}?id=${encodeURIComponent(id)}`);
  }

  reorderBanners(ids: string[]): Promise<IPlatformBannerActionResponse> {
    return http.post(PLATFORM_ADMIN_ENDPOINTS.BANNERS_REORDER, { ids });
  }
}

export const platformAdminService = new PlatformAdminService();
