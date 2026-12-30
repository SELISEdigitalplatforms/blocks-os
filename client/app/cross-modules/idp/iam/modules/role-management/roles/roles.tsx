import { useEffect } from "react";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { clearIamTransferSelection } from "@blocks-idp/iam/components/iam-transfer-actions";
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
  // The roles ticked for Export are this list's: leaving it clears them.
  useEffect(() => clearIamTransferSelection, []);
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
    <Card>
      <CardContent>
        <div className="mb-4">
          <RolesFilterToolBar />
        </div>
        <RolesList
          roles={rolesList}
          isLoading={loading}
          showDefaultOriginBadge={orgConfig?.isMultiOrgEnabled === true}
        />
        {!loading && data && data.totalCount > queryParams.pageSize && (
          <div className="mt-5 flex items-center md:justify-end">
            <Pagination
              compact
              page={queryParams.page}
              onChange={onPageChangeHandler}
              totalCount={totalCount}
              pageSize={queryParams.pageSize}
            />
          </div>
        )}
      </CardContent>
    </Card>
  );
};
