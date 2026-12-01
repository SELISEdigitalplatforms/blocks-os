import { ConfigsTableShell } from "@/components/configs-table-shell/configs-table-shell";
import { RolesList } from "./roles-list";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { useGetRoles } from "@blocks-idp/iam/hooks/use-roles";
import { useGetOrganizationConfig } from "@blocks-idp/iam/hooks/use-organization";
import { useProjectStore } from "@seliseblocks/genesis-os";
import {
  RolesFilterToolBar,
  useRolesFilterQueryParams,
  useRolesSortQueryParams,
} from "./roles-filter-toolbar";
export const Roles = () => {
  const { queryParams, setQueryParams } = useRolesFilterQueryParams();
  // Marking a role as default-derived only says something in a multi-organization tenant; with a
  // single organization every role is local and the badge would sit on every row.
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  const { data: orgConfig } = useGetOrganizationConfig(tenantId);
  const { sortQueryParams } = useRolesSortQueryParams();
  const { data, isLoading, isFetching } = useGetRoles({
    page: queryParams.page,
    pageSize: queryParams.pageSize,
    filter: {
      search: queryParams.search,
    },
    sort: sortQueryParams,
    organizationId: queryParams.orgId,
  });
  const onPageChangeHandler = (page: number) => {
    setQueryParams((params) => ({ ...params, page }));
  };
  const loading = isLoading || isFetching;
  const rolesList = data?.data || [];
  const totalCount = data?.totalCount || 0;
  return (
    // The notification table's shell: toolbar in the card header, table aligned under it,
    // pagination in the footer.
    <ConfigsTableShell
      toolbar={<RolesFilterToolBar />}
      bodyMinHeightClass="min-h-[200px]"
      footer={
        !loading && data && data.totalCount > queryParams.pageSize ? (
          <Pagination
            compact
            page={queryParams.page}
            onChange={onPageChangeHandler}
            totalCount={totalCount}
            pageSize={queryParams.pageSize}
          />
        ) : null
      }
    >
      <RolesList
        roles={rolesList}
        isLoading={loading}
        showDefaultOriginBadge={orgConfig?.isMultiOrgEnabled === true}
      />
    </ConfigsTableShell>
  );
};
