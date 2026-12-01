import { ConfigsTableShell } from "@/components/configs-table-shell/configs-table-shell";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { useGetSignupLinkConfigurations } from "@blocks-idp/iam/hooks/use-signup-link-configurations";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { isHttpErrorStatus } from "@/lib/http/http-error.util";
import {
  ConfigurationsFilterToolbar,
  useSignupLinkConfigurationsQueryParams,
} from "./configurations-filter-toolbar";
import { ConfigurationsList } from "./configurations-list";

export const SignupLinkConfigurations = () => {
  const { queryParams, setQueryParams } = useSignupLinkConfigurationsQueryParams();
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  const { data, isLoading, isFetching, isError, error, refetch, isFetched } =
    useGetSignupLinkConfigurations(
      {
        page: queryParams.page,
        pageSize: queryParams.pageSize,
        includeInactive: queryParams.includeInactive,
        search: queryParams.search || undefined,
      },
      { enabled: !!tenantId },
    );

  const loading = !tenantId || isLoading || (isFetching && !isFetched);
  const items = data?.items ?? [];
  const totalCount = data?.totalCount ?? 0;
  const isForbidden = isHttpErrorStatus(error, 403);
  const hasActiveFilters = Boolean(queryParams.search) || queryParams.includeInactive;

  // The notification table's shell: toolbar in the card header, table aligned under it,
  // pagination in the footer.
  return (
    <ConfigsTableShell
      toolbar={isForbidden ? undefined : <ConfigurationsFilterToolbar />}
      bodyMinHeightClass="min-h-[200px]"
      footer={
        !loading && !isForbidden && !isError && totalCount > queryParams.pageSize ? (
          <Pagination
            compact
            page={queryParams.page}
            onChange={(page) => setQueryParams((params) => ({ ...params, page }))}
            totalCount={totalCount}
            pageSize={queryParams.pageSize}
          />
        ) : null
      }
    >
      <ConfigurationsList
        items={items}
        isLoading={loading}
        hasActiveFilters={hasActiveFilters}
        onClearFilters={() => setQueryParams(null)}
        isForbidden={isForbidden}
        isError={isError && !isForbidden}
        onRetry={() => {
          void refetch();
        }}
      />
    </ConfigsTableShell>
  );
};
