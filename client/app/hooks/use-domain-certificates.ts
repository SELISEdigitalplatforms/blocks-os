import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@seliseblocks/genesis-os/utils";
import { projectService as crossProjectService } from "@blocks-identifier/services/project.service";
import { useProjectTenantId } from "@/hooks/use-domain-setup";
import type { IDomain } from "@/models/project.model";
import type { IDomainCertificatesResponse } from "@/models/domain-certificate.model";
import {
  applyRecheck,
  isCheckableDomain,
} from "@/pages/dashboard/components/domain/certificate-state";

/** Answers stay fresh for 5 minutes, so focusing the tab again does not re-check every domain. */
const CERTIFICATES_STALE_TIME = 5 * 60 * 1000;

/**
 * Keyed under ["identifier", "project", tenantId] like the project itself, so every invalidation that
 * changes the domain list (add, edit, delete, verify) refetches the certificates too.
 */
export const domainCertificatesQueryKey = (tenantId: string | null | undefined) => [
  "identifier",
  "project",
  tenantId,
  "domain-certificates",
];

/**
 * The certificates of the project's verified custom domains, in one request. Sent only when at least
 * one domain could have a certificate to check (verified and not a platform subdomain).
 */
export const useDomainCertificates = (applications: IDomain[]) => {
  const { isInitialized, tenantId } = useProjectTenantId();
  const hasCheckableDomain = applications.some(isCheckableDomain);

  return useQuery({
    queryKey: domainCertificatesQueryKey(tenantId),
    queryFn: () => crossProjectService.getDomainCertificates(),
    enabled: isInitialized && Boolean(tenantId) && hasCheckableDomain,
    staleTime: CERTIFICATES_STALE_TIME,
  });
};

/**
 * "Check again" for one domain. A success replaces that domain's entry (and the API certificate of
 * entries sharing its API host) in the cached list; nothing else is refetched. A refusal shows the
 * server's message and keeps the data shown before.
 */
export const useRecheckDomainCertificates = () => {
  const queryClient = useQueryClient();
  const { tenantId } = useProjectTenantId();

  return useMutation({
    mutationFn: (domain: string) => crossProjectService.recheckDomainCertificates({ domain }),
    onSuccess: (response) => {
      if (!response.isSuccess) {
        showErrorToast({ errors: response.errors });
        return;
      }
      queryClient.setQueryData<IDomainCertificatesResponse>(
        domainCertificatesQueryKey(tenantId),
        (current) => (current ? applyRecheck(current, response) : current),
      );
    },
    onError: () => {
      showErrorToast({ errors: tStatic("os.dashboard", "DOMAIN_CERTIFICATES.UNAVAILABLE") });
    },
  });
};
