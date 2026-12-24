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

describe("banners", () => {
  const service = new PlatformAdminService();

  beforeEach(() => vi.clearAllMocks());

  it("reads the list and one banner from the banners controller", async () => {
    vi.mocked(http.get).mockResolvedValue({ isSuccess: true });

    await service.getBanners();
    await service.getBanner("b 1/2");

    expect(http.get).toHaveBeenNthCalledWith(1, "/api/os/PlatformAdminBanners/List");
    expect(http.get).toHaveBeenNthCalledWith(2, "/api/os/PlatformAdminBanners/Get?id=b%201%2F2");
  });

  it("posts a save and a reorder, and deletes by id", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true });
    vi.mocked(http.delete).mockResolvedValue({ isSuccess: true });
    const request = {
      id: null,
      version: null,
      name: "Maintenance",
      message: "We are down on Saturday",
      type: "Warning" as const,
      isClosable: true,
      reopenAfterHours: 24,
      allApps: true,
      apps: [],
      startsAt: null,
      endsAt: null,
      isEnabled: false,
      details: null,
    };

    await service.saveBanner(request);
    await service.reorderBanners(["b", "a"]);
    await service.deleteBanner("b-1");

    expect(http.post).toHaveBeenNthCalledWith(1, PLATFORM_ADMIN_ENDPOINTS.BANNERS_SAVE, request);
    expect(http.post).toHaveBeenNthCalledWith(2, PLATFORM_ADMIN_ENDPOINTS.BANNERS_REORDER, {
      ids: ["b", "a"],
    });
    expect(http.delete).toHaveBeenCalledWith("/api/os/PlatformAdminBanners/Delete?id=b-1");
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
