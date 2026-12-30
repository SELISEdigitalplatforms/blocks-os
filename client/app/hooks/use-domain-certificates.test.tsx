import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { projectService as crossProjectService } from "@blocks-identifier/services/project.service";
import type { IDomain } from "@/models/project.model";
import type {
  IDomainCertificate,
  IDomainCertificatesResponse,
} from "@/models/domain-certificate.model";
import {
  domainCertificatesQueryKey,
  useDomainCertificates,
  useRecheckDomainCertificates,
} from "./use-domain-certificates";

const { showErrorToast, impersonate } = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  impersonate: {
    current: {
      isInitialized: true,
      isImpersonated: false,
      impersonatedTenantId: "",
      originalTenantId: "tenant-1",
    },
  },
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useImpersonateStore: vi.fn(() => impersonate.current),
}));
vi.mock("@seliseblocks/genesis-os/utils", () => ({ showErrorToast }));
vi.mock("@blocks-identifier/services/project.service", () => ({
  projectService: {
    getDomainCertificates: vi.fn(),
    recheckDomainCertificates: vi.fn(),
  },
}));

const cert = (host: string, overrides: Partial<IDomainCertificate> = {}): IDomainCertificate => ({
  host,
  state: "valid",
  problem: null,
  expiresAt: "2027-02-21T03:12:00Z",
  daysRemaining: 73,
  issuer: "Let's Encrypt",
  servedFor: null,
  checkedAt: "2026-12-10T11:48:00Z",
  ...overrides,
});

const verified = [
  { domain: "https://app.selise.club", isDomainVerified: true, domainType: "Custom" },
] as unknown as IDomain[];

const response = (): IDomainCertificatesResponse => ({
  isSuccess: true,
  errors: null,
  warningDays: 5,
  domains: [
    {
      domain: "https://app.selise.club",
      state: "expiring",
      domainCertificate: cert("app.selise.club"),
      apiCertificate: cert("blocksapi.selise.club", { state: "expiring", daysRemaining: 2 }),
    },
    {
      domain: "https://portal.selise.club",
      state: "expiring",
      domainCertificate: cert("portal.selise.club"),
      apiCertificate: cert("blocksapi.selise.club", { state: "expiring", daysRemaining: 2 }),
    },
  ],
});

const setup = () => {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return { queryClient, wrapper };
};

beforeEach(() => {
  vi.clearAllMocks();
  impersonate.current = {
    isInitialized: true,
    isImpersonated: false,
    impersonatedTenantId: "",
    originalTenantId: "tenant-1",
  };
});

describe("useDomainCertificates", () => {
  it("loads every certificate in one request under the project's key (C6)", async () => {
    vi.mocked(crossProjectService.getDomainCertificates).mockResolvedValue(response());
    const { queryClient, wrapper } = setup();

    const { result } = renderHook(() => useDomainCertificates(verified), { wrapper });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(crossProjectService.getDomainCertificates).toHaveBeenCalledTimes(1);
    expect(queryClient.getQueryData(domainCertificatesQueryKey("tenant-1"))).toEqual(response());
  });

  it("sends no request without a verified custom domain (C1)", () => {
    const { wrapper } = setup();
    const unverified = [
      { domain: "a.example.com", isDomainVerified: false, domainType: "Custom" },
      { domain: "x.seliseblocks.com", isDomainVerified: true, domainType: "PlatformSubdomain" },
    ] as unknown as IDomain[];

    const { result } = renderHook(() => useDomainCertificates(unverified), { wrapper });

    expect(result.current.fetchStatus).toBe("idle");
    expect(crossProjectService.getDomainCertificates).not.toHaveBeenCalled();
  });

  it("waits for the project to be known", () => {
    impersonate.current = { ...impersonate.current, isInitialized: false };
    const { wrapper } = setup();

    renderHook(() => useDomainCertificates(verified), { wrapper });

    expect(crossProjectService.getDomainCertificates).not.toHaveBeenCalled();
  });

  it("uses the impersonated project's key", () => {
    impersonate.current = {
      ...impersonate.current,
      isImpersonated: true,
      impersonatedTenantId: "tenant-2",
    };
    vi.mocked(crossProjectService.getDomainCertificates).mockResolvedValue(response());
    const { queryClient, wrapper } = setup();

    renderHook(() => useDomainCertificates(verified), { wrapper });

    expect(
      queryClient.getQueryCache().find({ queryKey: domainCertificatesQueryKey("tenant-2") }),
    ).toBeTruthy();
  });
});

describe("useRecheckDomainCertificates", () => {
  it("puts the fresh answer in the list, also on entries sharing the API host (H11, Q6)", async () => {
    const { queryClient, wrapper } = setup();
    queryClient.setQueryData(domainCertificatesQueryKey("tenant-1"), response());
    const renewed = cert("blocksapi.selise.club", { checkedAt: "2026-12-10T12:00:00Z" });
    vi.mocked(crossProjectService.recheckDomainCertificates).mockResolvedValue({
      isSuccess: true,
      errors: null,
      warningDays: 5,
      domains: [
        {
          domain: "https://app.selise.club",
          state: "valid",
          domainCertificate: cert("app.selise.club"),
          apiCertificate: renewed,
        },
      ],
    });

    const { result } = renderHook(() => useRecheckDomainCertificates(), { wrapper });
    await act(() => result.current.mutateAsync("https://app.selise.club"));

    expect(crossProjectService.recheckDomainCertificates).toHaveBeenCalledWith({
      domain: "https://app.selise.club",
    });
    const data = queryClient.getQueryData<IDomainCertificatesResponse>(
      domainCertificatesQueryKey("tenant-1"),
    );
    expect(data?.domains.map((item) => item.state)).toEqual(["valid", "valid"]);
    expect(data?.domains[1].apiCertificate).toEqual(renewed);
    expect(showErrorToast).not.toHaveBeenCalled();
  });

  it("shows the server's message and keeps the list when the check is refused (E9)", async () => {
    const { queryClient, wrapper } = setup();
    queryClient.setQueryData(domainCertificatesQueryKey("tenant-1"), response());
    const errors = { domain_not_found: "`a.example.com` is not registered on this project." };
    vi.mocked(crossProjectService.recheckDomainCertificates).mockResolvedValue({
      isSuccess: false,
      errors,
      warningDays: 5,
      domains: [],
    });

    const { result } = renderHook(() => useRecheckDomainCertificates(), { wrapper });
    await act(() => result.current.mutateAsync("a.example.com"));

    expect(showErrorToast).toHaveBeenCalledWith({ errors });
    expect(queryClient.getQueryData(domainCertificatesQueryKey("tenant-1"))).toEqual(response());
  });

  it("says the certificates couldn't be checked when the request fails", async () => {
    const { wrapper } = setup();
    vi.mocked(crossProjectService.recheckDomainCertificates).mockRejectedValue(
      new Error("network"),
    );

    const { result } = renderHook(() => useRecheckDomainCertificates(), { wrapper });
    await act(async () => {
      await result.current.mutateAsync("a.example.com").catch(() => undefined);
    });

    expect(showErrorToast).toHaveBeenCalledWith({
      errors: "Couldn't check the certificates right now.",
    });
  });

  it("leaves an empty cache alone", async () => {
    const { queryClient, wrapper } = setup();
    vi.mocked(crossProjectService.recheckDomainCertificates).mockResolvedValue(response());

    const { result } = renderHook(() => useRecheckDomainCertificates(), { wrapper });
    await act(() => result.current.mutateAsync("https://app.selise.club"));

    expect(queryClient.getQueryData(domainCertificatesQueryKey("tenant-1"))).toBeUndefined();
  });
});
