import { TableToolbar } from "@/components/table-toolbar/table-toolbar";
import type { ReactNode } from "react";
import { Card, CardContent, CardHeader } from "@/layouts/project-overview/project-card";
import { Pagination } from "@/layouts/project-overview/project-pagination";
import { UseGetPeopleReturnType } from "@/hooks/use-people";
import { PeopleFilterToolbar } from "./people-filter-toolbar";
import { PeopleTable } from "./people-table";

type PeopleListProps = {
  toolbarActions?: ReactNode;
  showToolbar?: boolean;
  data: UseGetPeopleReturnType | undefined;
  /** Each row action is gated on its own grant; only Transfer Ownership is owner-only. */
  canInvite?: boolean;
  canRemove?: boolean;
  isOwner?: boolean;
  isPeopleLoading: boolean;
  page: number;
  pageSize: number;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
};
export const PeopleList = ({
  data,
  toolbarActions,
  showToolbar = true,
  canInvite = false,
  canRemove = false,
  isOwner = false,
  isPeopleLoading,
  page,
  pageSize,
  onPageChange,
  onPageSizeChange,
}: PeopleListProps) => {
  const peoples = data?.peoples || [];
  const totalCount = data?.totalCount || 0;

  return (
    <Card className="overflow-hidden p-0">
      {showToolbar && (
        <CardHeader className="mb-0 border-b border-border/60 px-5 py-3">
          <TableToolbar actions={toolbarActions}>
            <PeopleFilterToolbar />
          </TableToolbar>
        </CardHeader>
      )}
      <CardContent className="flex flex-col [&_[data-table-container]]:rounded-none [&_[data-table-container]]:shadow-none">
        <div className="text-card-foreground">
          <PeopleTable
            people={peoples}
            isLoading={isPeopleLoading}
            canInvite={canInvite}
            canRemove={canRemove}
            isOwner={isOwner}
          />
        </div>

        {!isPeopleLoading && peoples.length > 0 && (
          <div className="flex items-center justify-end border-t border-border/60 px-5 py-3">
            <Pagination
              page={page}
              pageSize={pageSize}
              totalCount={totalCount}
              pageSizeOptions={[10, 20, 50, 100]}
              onChange={onPageChange}
              onPageSizeChange={onPageSizeChange}
            />
          </div>
        )}
      </CardContent>
    </Card>
  );
};
