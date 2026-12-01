import type { SortValue } from "@seliseblocks/genesis-os/components";
import { Button } from "@/components/ui-kits/button/button";
import { MonitorPageHeader } from "@/modules/monitor/components/common/page-header";
import IncidentList from "@/modules/monitor/components/incident/incident-list";
import { useIncidentFilterQueryParams } from "@/modules/monitor/components/incident/use-incident-query-filter-params";
import { useGetAllIncidentList } from "@/modules/monitor/hooks/use-alerts";
import { ArrowLeft } from "lucide-react";
import { useNavigate, useParams } from "react-router";
import { useT } from "@seliseblocks/genesis-os/i18n";

const IncidentPage = () => {
  const { t } = useT("monitor.console");
  const navigate = useNavigate();
  const { id } = useParams();
  const monitorId = id || "";

  const { queryParams, setQueryParams } = useIncidentFilterQueryParams({
    property: "started_time",
    isDescending: true,
  });

  const { data, isLoading } = useGetAllIncidentList({
    monitorId,
    pageNumber: queryParams.page,
    pageSize: queryParams.pageSize,
    sortProperty: queryParams.sortProperty,
    sortIsDescending: queryParams.isDescending,
  });
  const handlePageChange = (page: number) => {
    setQueryParams((params) => ({ ...params, page }));
  };
  const handleSortChange = (params: SortValue) => {
    setQueryParams((prev) => ({
      ...prev,
      sortProperty: params.property,
      isDescending: params.isDescending,
    }));
  };

  return (
    <div className="flex flex-col gap-[22px]">
      <MonitorPageHeader
        leading={
          <Button
            size="icon"
            variant="ghost"
            className="mt-0.5 h-8 w-8 shrink-0 rounded-lg"
            aria-label={t("common:BACK")}
            onClick={() => navigate(-1)}
          >
            <ArrowLeft aria-hidden="true" className="h-5 w-5" />
          </Button>
        }
        title={t("INCIDENT_PAGE.TITLE")}
      />
      <section aria-label={t("INCIDENT_PAGE.TITLE")} className="frost-card min-w-0 overflow-hidden">
        <IncidentList
          isLoading={isLoading}
          data={data?.data || []}
          totalCount={data?.totalCount}
          pageSize={queryParams.pageSize}
          pageNumber={queryParams.page}
          onPageChange={handlePageChange}
          sortQueryParams={{
            property: queryParams.sortProperty,
            isDescending: queryParams.isDescending,
          }}
          onSortChange={handleSortChange}
        />
      </section>
    </div>
  );
};
export default IncidentPage;
