import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import {
  PLATFORM_ADMIN_ENDPOINTS,
  PlatformAdminService,
  toTenantsQueryString,
} from "@/pages/platform-admin/platform-admin.service";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

describe("PlatformAdminService", () => {
  let service: PlatformAdminService;

  beforeEach(() => {
    service = new PlatformAdminService();
    vi.clearAllMocks();
  });

  it("asks the os area whether the caller is a platform admin", async () => {
    vi.mocked(http.get).mockResolvedValue({
      isSuccess: true,
      isPlatformAdmin: true,
      canReadTenants: true,
    });

    const result = await service.getAccess();

    expect(http.get).toHaveBeenCalledWith("/api/os/PlatformAdmin/Me");
    expect(result.canReadTenants).toBe(true);
  });

  it("reads one page of tenants with only the filters that are set", async () => {
    vi.mocked(http.get).mockResolvedValue({ isSuccess: true, tenants: [], totalCount: 0 });

    await service.getTenants({
      page: 2,
      pageSize: 50,
      search: "  acme ",
      environment: "",
      isDisabled: false,
    });

    expect(http.get).toHaveBeenCalledWith(
      `${PLATFORM_ADMIN_ENDPOINTS.TENANTS}?page=2&pageSize=50&search=acme&isDisabled=false`,
    );
  });
});

describe("renewCertificate", () => {
  it("posts the tenant id to the renew endpoint", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true, tenantId: "T-1" });

    await new PlatformAdminService().renewCertificate("T-1");

    expect(http.post).toHaveBeenCalledWith(PLATFORM_ADMIN_ENDPOINTS.RENEW_CERTIFICATE, {
      tenantId: "T-1",
    });
  });
});

describe("toTenantsQueryString", () => {
  it("adds the sort when it is set", () => {
    expect(
      toTenantsQueryString({
        page: 0,
        pageSize: 20,
        sortBy: "CertificateExpiry",
        descending: false,
      }),
    ).toBe("page=0&pageSize=20&sortBy=CertificateExpiry&descending=false");
  });

  it("leaves out blank filters and an unset status", () => {
    expect(
      toTenantsQueryString({ page: 0, pageSize: 20, search: "  ", environment: undefined }),
    ).toBe("page=0&pageSize=20");
  });

  it("encodes the search text", () => {
    expect(
      toTenantsQueryString({ page: 0, pageSize: 20, search: "a&b=c", environment: "prod" }),
    ).toBe("page=0&pageSize=20&search=a%26b%3Dc&environment=prod");
  });
});
