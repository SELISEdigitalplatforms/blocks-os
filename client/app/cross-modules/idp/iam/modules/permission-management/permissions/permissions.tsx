import { ConfigsTableShell } from "@/components/configs-table-shell/configs-table-shell";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { useGetPermissions } from "@blocks-idp/iam/hooks/use-permission";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { PermissionsList } from "./permissions-list";
import {
  PermissionsFilterToolbar,
  usePermissionsFilterQuaryParams,
  usePermissionsSortQuaryParams,
} from "./permissions-filter-toolbar";
import { PermissionsGroupBySeverity } from "./permissions-group-severity";
export function Permissions() {
  const { tenantId } = useProjectStore().selectedProject || { tenantId: "" };
  const { queryParams, setQueryParams } = usePermissionsFilterQuaryParams();
  const { sortQueryParams } = usePermissionsSortQuaryParams();
  const { isLoading, isFetching, data } = useGetPermissions({
    ...queryParams,
    sort: sortQueryParams,
    isBuiltIn: queryParams.isBuiltIn === "yes" ? "yes" : queryParams.isBuiltIn === "no" ? "no" : "",
    type: Number(queryParams.type),
    projectKey: tenantId,
    roles: [],
  });
  const onPageChangeHandler = (page: number) => {
    setQueryParams((prev) => ({
      ...prev,
      page,
    }));
  };
  const onPageSizeChangeHandler = (pageSize: number) => {
    setQueryParams((prev) => ({
      ...prev,
      pageSize,
      page: 0,
    }));
  };
  const loading = isLoading || isFetching;
  const permissionsList = data?.data || [];
  const totalCount = data?.totalCount || 0;
  return (
    <div className=" grid gap-4">
      <PermissionsGroupBySeverity />
      {/* The notification table's shell: toolbar in the card header, table aligned under it,
          pagination in the footer. */}
      <ConfigsTableShell
        toolbar={<PermissionsFilterToolbar />}
        bodyMinHeightClass="min-h-[200px]"
        footer={
          loading ? null : (
            <Pagination
              compact
              page={queryParams.page}
              onChange={onPageChangeHandler}
              totalCount={totalCount}
              onPageSizeChange={onPageSizeChangeHandler}
              pageSize={queryParams.pageSize}
            />
          )
        }
      >
        <PermissionsList permissions={permissionsList} isLoading={loading} />
      </ConfigsTableShell>
    </div>
  );
}
