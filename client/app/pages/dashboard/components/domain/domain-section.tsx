import { useMemo, useRef, useState } from "react";
import { Plus } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { DashboardSectionCard } from "@seliseblocks/genesis-os/components";
import { DomainFormDialog } from "./domain-form-dialog";
import { DomainTable, type DomainTableHandle } from "./domain-table";
import type { IDomain } from "@/models/project.model";
import { useT } from "@seliseblocks/genesis-os";
import { useDomainCertificates } from "@/hooks/use-domain-certificates";
import { useProjectTenantId } from "@/hooks/use-domain-setup";
import type { CertificatesView } from "./certificate-lock";
import { CertificatesPill } from "./certificates-pill";
import { useCan } from "@/lib/feature-access/feature-access-context";

interface DomainsSectionProps {
  applications: IDomain[];
}

export const DomainsSection = ({ applications }: DomainsSectionProps) => {
  const { t } = useT("os.dashboard");
  // Everyone sees the page; adding a domain needs "Set up domains" (SPEC37 Appendix B).
  const canManageDomains = useCan()("overview", "domains");
  const [addDialogOpen, setAddDialogOpen] = useState(false);
  const tableRef = useRef<DomainTableHandle>(null);
  const { tenantId } = useProjectTenantId();
  const certificates = useDomainCertificates(applications);
  const { data, isError, isLoading } = certificates;

  // The table renders from the project's domains whatever the certificates request is doing (C13).
  const certificatesView = useMemo<CertificatesView>(() => {
    if (data?.isSuccess) {
      return {
        status: "ready",
        byDomain: new Map(data.domains.map((item) => [item.domain, item])),
      };
    }
    if (isError || data?.isSuccess === false) return { status: "error" };
    if (isLoading) return { status: "pending" };
    return { status: "idle" };
  }, [data, isError, isLoading]);

  return (
    <>
      {/* Add dialog — self-contained here, no prop callbacks needed */}
      <DomainFormDialog
        open={addDialogOpen}
        onOpenChange={setAddDialogOpen}
        // No application prop → add mode
      />

      {/* The "Go to Domains" target of the Repositories section's Custom domains dialog. */}
      <section id="domains">
        <DashboardSectionCard
          title={t("DOMAIN_SECTION.DOMAINS")}
          description={t("DOMAIN_SECTION.DOMAINS_WHERE_YOUR_APPS_ARE")}
          contentClassName="p-0"
          headerRight={
            <div className="flex flex-wrap items-center gap-2">
              {certificatesView.status === "ready" && data && (
                <CertificatesPill
                  items={data.domains}
                  tenantId={tenantId ?? ""}
                  locate={(domain) => tableRef.current?.locate(domain) ?? null}
                  onShow={(domain) => tableRef.current?.show(domain)}
                />
              )}
              {canManageDomains && (
                <Button
                  variant="outline"
                  size="sm"
                  className="gap-1.5"
                  onClick={() => setAddDialogOpen(true)}
                >
                  <Plus className="h-4 w-4" />
                  {t("DOMAIN_SECTION.ADD_DOMAIN")}
                </Button>
              )}
            </div>
          }
        >
          <DomainTable ref={tableRef} data={applications} certificates={certificatesView} />
        </DashboardSectionCard>
      </section>
    </>
  );
};
