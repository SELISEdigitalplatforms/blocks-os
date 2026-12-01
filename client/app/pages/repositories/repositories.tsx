import { projectText } from "@/layouts/project-overview/project-text";
import { PageHeader } from "@/components/page-header/page-header";
import { TableToolbar } from "@/components/table-toolbar/table-toolbar";
import { TableRowsSkeleton } from "@/components/table-skeleton/table-rows-skeleton";
import { SearchInput } from "@/layouts/project-overview/project-search";
import { parseAsBoolean, useQueryState } from "nuqs";
import { useProjectStore, useT, tStatic } from "@seliseblocks/genesis-os";
import { useGetAssets, useAddAssets, useDeleteAsset } from "@/hooks/use-project";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { Plus, Github, FolderGit2, Trash2 } from "lucide-react";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { formatDate } from "@/lib/utils";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { Button } from "@/layouts/project-overview/project-button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { useEffect, useMemo, useState } from "react";
import { toast } from "@/hooks/use-toast";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/layouts/project-overview/project-table";
import { ColumnDef, flexRender, getCoreRowModel, useReactTable } from "@tanstack/react-table";
import { Pagination } from "@/layouts/project-overview/project-pagination";
import { Card, CardContent } from "@/layouts/project-overview/project-card";
import { AssetMutationStatus, IResource } from "@blocks-identifier/models/project.model";
import { IRepository } from "@/cross-modules/devops/models/github-info";
import { useDebounce } from "@seliseblocks/genesis-os/hooks";
import { useValidateAuthorization } from "@/cross-modules/devops/hooks/github-info";
import { RepositorySelectionModal } from "@/components/repository-selection-modal/repository-selection-modal";
import ProviderButtons from "@/cross-modules/devops/components/deployment-steps/render-repos/render-provider";

const I18N_MODULE = "os.repositories";
// Repositories linked before the field existed carry .NET's DateTime.MinValue, which is not a
// real creation date, so those read as unknown rather than 01/01/0001.
const formatCreatedDate = (value?: string) => {
  if (!value) return "—";
  const parsed = new Date(value);
  if (Number.isNaN(parsed.getTime()) || parsed.getUTCFullYear() <= 1) return "—";
  return formatDate(parsed, true);
};
const ADD_REPOSITORY_MESSAGES: Record<AssetMutationStatus, string> = {
  get Added() {
    return tStatic(I18N_MODULE, "REPOSITORIES.REPOSITORY_ADDED_SUCCESSFULLY");
  },
  get Updated() {
    return tStatic(I18N_MODULE, "REPOSITORIES.REPOSITORY_DETAILS_UPDATED_SUCCESSFULLY");
  },
  get Unchanged() {
    return tStatic(I18N_MODULE, "REPOSITORIES.REPOSITORY_IS_ALREADY_UP");
  },
  get Restored() {
    return tStatic(I18N_MODULE, "REPOSITORIES.REPOSITORY_RESTORED_SUCCESSFULLY");
  },
};
// Rendered by flexRender as a component, so it reads the language itself.
function ActionsHeader() {
  const { t } = useT(I18N_MODULE);
  return <span className="sr-only">{t("common:ACTIONS")}</span>;
}

export const RepositoriesPage = () => {
  const { t } = useT(I18N_MODULE);
  const groupId = useProjectStore().selectedTenantGroup;
  const [pageNumber, setPageNumber] = useState(0);
  const [pageSize] = useState(12);
  const [searchText, setSearchText] = useState("");
  const debouncedSearchText = useDebounce(searchText, 500);
  const {
    data: resourcesResponse,
    isLoading: isLoadingAssets,
    isFetching: isFetchingAssets,
    refetch,
  } = useGetAssets(groupId ?? "", pageNumber, pageSize, debouncedSearchText);
  useEffect(() => {
    setPageNumber(0);
  }, [debouncedSearchText]);
  const [repositoryModalOpen, setRepositoryModalOpen] = useState(false);
  const [selectRepositoryModalOpen, setSelectRepositoryModalOpen] = useState(false);
  const [repositoryToRemove, setRepositoryToRemove] = useState<IResource | null>(null);
  const { data: _isAuthenticated, refetch: refetchAuthorization } = useValidateAuthorization();
  const { mutateAsync } = useAddAssets();
  const { mutateAsync: deleteAsset, isPending: isRemoving } = useDeleteAsset();

  // Adding and removing a repository are separate grants, and removing one also tears down
  // its running deployments — so the two buttons are gated apart.
  const { can } = useProjectPermissions(groupId ?? undefined);
  const canAdd = can("repositories", "add");
  const canDelete = can("repositories", "delete");
  // Handler for Add Repository button click
  const handleAddRepositoryClick = async () => {
    try {
      const authResult = await refetchAuthorization();
      if (authResult.data?.isSuccess) {
        setSelectRepositoryModalOpen(true);
      } else {
        setRepositoryModalOpen(true);
      }
    } catch (error) {
      console.error("Authorization check failed:", error);
      setRepositoryModalOpen(true);
    }
  };
  const [addRepo, setAddRepo] = useQueryState("addRepo", parseAsBoolean.withDefault(false));
  useEffect(() => {
    if (!addRepo || !canAdd) return;
    void handleAddRepositoryClick();
    void setAddRepo(null);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- run the same authorized add action requested by the URL
  }, [addRepo, canAdd]);
  const handleProviderClose = (verifyAuth?: boolean) => {
    setRepositoryModalOpen(false);
    if (verifyAuth) {
      setSelectRepositoryModalOpen(true);
    }
  };
  const onAddRepo = async (repo: IRepository) => {
    try {
      setSelectRepositoryModalOpen(false);
      // A repository keeps its id across a rename, so the server may have refreshed the stored
      // name and link rather than linking a new repository. Say which one happened.
      const result = await mutateAsync({
        tenantGroupId: groupId ?? "",
        resource: {
          resourceId: String(repo.id),
          name: repo.full_name,
          link: repo.html_url,
        },
      });
      toast({
        title: t("common:SUCCESS"),
        description: ADD_REPOSITORY_MESSAGES[result?.status] ?? ADD_REPOSITORY_MESSAGES.Added,
        variant: "success",
      });
      refetch();
    } catch (error) {
      toast({
        title: t("common:ERROR"),
        description: error instanceof Error ? error.message : t("REPOSITORIES.AN_ERROR_OCCURRED"),
        variant: "destructive",
      });
      setSelectRepositoryModalOpen(false);
    }
  };
  const onRemoveRepo = async () => {
    if (!repositoryToRemove) return;
    try {
      await deleteAsset({
        tenantGroupId: groupId ?? "",
        resourceId: repositoryToRemove.resourceId,
      });
      // Removing the only row on the last page would otherwise leave the table stranded past
      // the end of the list.
      if (pageResources.length === 1 && pageNumber > 0) setPageNumber(pageNumber - 1);
      setRepositoryToRemove(null);
      toast({
        title: t("common:SUCCESS"),
        description: t("REPOSITORIES.REPOSITORY_REMOVED_SUCCESSFULLY"),
        variant: "success",
      });
      refetch();
    } catch (error) {
      setRepositoryToRemove(null);
      toast({
        title: t("common:ERROR"),
        description: error instanceof Error ? error.message : t("REPOSITORIES.AN_ERROR_OCCURRED"),
        variant: "destructive",
      });
    }
  };
  const columns = useMemo<ColumnDef<IResource>[]>(
    () => [
      {
        id: "name",
        accessorFn: (row) => `${row.name}`.trim(),
        header: () => (
          <div className="flex items-center">
            <span className="text-[11px] font-semibold uppercase tracking-[0.08em] text-primary">
              {t("common:NAME")}
            </span>
          </div>
        ),
        cell: (repos) => <div className="truncate">{repos.row.original.name}</div>,
      },
      {
        id: "repo link",
        accessorFn: (row) => `${row.link}`.trim(),
        header: () => (
          <div className="flex items-center">
            <span className="text-[11px] font-semibold uppercase tracking-[0.08em] text-primary">
              {t("REPOSITORIES.REPO_LINK")}
            </span>
          </div>
        ),
        cell: (repos) => (
          <div className="truncate">
            <span
              onClick={() => window.open(repos.row.original.link, "_blank", "noopener,noreferrer")}
              className="cursor-pointer text-blue-600 hover:underline"
            >
              {repos.row.original.link}
            </span>
          </div>
        ),
      },
      {
        id: "source",
        accessorFn: (row) => `${row.resourceId}`.trim(),
        header: () => (
          <div className="flex items-center">
            <span className="text-[11px] font-semibold uppercase tracking-[0.08em] text-primary">
              {t("REPOSITORIES.SOURCE")}
            </span>
          </div>
        ),
        cell: () => (
          <div className="flex flex-row">
            <Github className="mr-2 inline-block h-5 w-5" />
            <div className="truncate">{t("REPOSITORIES.GITHUB")}</div>
          </div>
        ),
      },
      {
        id: "created",
        accessorFn: (row) => `${row.createdDate ?? ""}`,
        header: () => (
          <div className="flex items-center">
            <span className="text-[11px] font-semibold uppercase tracking-[0.08em] text-primary">
              {t("REPOSITORIES.CREATED")}
            </span>
          </div>
        ),
        cell: (repos) => (
          <div className="truncate">{formatCreatedDate(repos.row.original.createdDate)}</div>
        ),
      },
      {
        id: "actions",
        header: ActionsHeader,
        cell: (repos) => (
          <div className="flex justify-end">
            {canDelete && (
              <Button
                variant="ghost"
                size="sm"
                className="h-8 w-8 p-0 text-destructive hover:text-destructive"
                aria-label={t("REPOSITORIES.REMOVE", { name: repos.row.original.name })}
                onClick={() => setRepositoryToRemove(repos.row.original)}
              >
                <Trash2 className="h-4 w-4" />
              </Button>
            )}
          </div>
        ),
      },
    ],
    [canDelete, t],
  );
  // The server returns one page of resources plus the count of everything the current search
  // matches, so neither list is filtered or sliced again here.
  const pageResources = useMemo(
    () => resourcesResponse?.assets?.resources ?? [],
    [resourcesResponse?.assets?.resources],
  );
  const totalCount = resourcesResponse?.totalCount ?? 0;
  const table = useReactTable({
    data: pageResources,
    columns,
    getCoreRowModel: getCoreRowModel(),
  });
  const onPageChangeHandler = (page: number) => {
    setPageNumber(page);
  };
  const isSearching = Boolean(searchText.trim());
  // A search that matches nothing is not an empty project, so the search field has to stay.
  // While a fetch is in flight the counts still describe the previous query, which would flash
  // the empty state when a search is cleared.
  const isEmptyWithoutSearch =
    totalCount === 0 && !isSearching && !isLoadingAssets && !isFetchingAssets;
  const hasRepositories = totalCount > 0 || isSearching || isLoadingAssets;
  const repositoryModals = (
    <>
      <Dialog open={repositoryModalOpen} onOpenChange={setRepositoryModalOpen}>
        <DialogContent className="w-[calc(100%-2rem)] rounded-lg border p-6 shadow-lg md:w-[425px]">
          <DialogHeader>
            <DialogTitle>{t("REPOSITORIES.CONNECT_REPOSITORY")}</DialogTitle>
            <DialogDescription>{t("REPOSITORIES.SELECT_A_GIT_PROVIDER_TO")}</DialogDescription>
          </DialogHeader>
          <ProviderButtons destination="/intermediate-page" onClose={handleProviderClose} />
        </DialogContent>
      </Dialog>
      <RepositorySelectionModal
        open={selectRepositoryModalOpen}
        onOpenChange={setSelectRepositoryModalOpen}
        onSelectRepository={onAddRepo}
        title={t("REPOSITORIES.SELECT_REPOSITORY")}
        description={t("REPOSITORIES.SELECT_THE_REPOSITORIES_YOU_WANT")}
      />
      <Dialog
        open={Boolean(repositoryToRemove)}
        onOpenChange={(open) => !open && setRepositoryToRemove(null)}
      >
        <ConfirmationModal
          onCancel={() => setRepositoryToRemove(null)}
          onConfirm={onRemoveRepo}
          data={{
            dialogTitle: t("REPOSITORIES.REMOVE_THIS_REPOSITORY"),
            dialogSubtitle: (
              <>
                <p>
                  {t("REPOSITORIES.WILL_NO_LONGER_BE_LISTED", {
                    span: `${repositoryToRemove?.name}`,
                  })}
                </p>
                <p>{t("REPOSITORIES.YOU_CAN_ADD_IT_AGAIN")}</p>
              </>
            ),
            confirmButton: t("common:REMOVE"),
          }}
          buttonState={{ confirm: { disable: isRemoving } }}
        />
      </Dialog>
    </>
  );

  const tableActions = canAdd ? (
    <Button size="sm" className="h-9 gap-2" onClick={handleAddRepositoryClick}>
      <Plus className="h-4 w-4" />
      {t("REPOSITORIES.ADD_REPOSITORY")}
    </Button>
  ) : null;
  return (
    <main className="p-6">
      <PageHeader
        title={projectText("UI_REPOSITORIES")}
        description={projectText(
          "UI_CODE_THAT_BUILDS_AND_DEPLOYS_INTO_EVERY_ENVIRONMENT_OF_THIS_PROJECT",
        )}
        className="mb-3 sm:mb-4"
        toolbar={
          <TableToolbar actions={tableActions}>
            {hasRepositories && (
              <SearchInput
                placeholder={projectText("UI_SEARCH_REPOSITORIES")}
                debounceMs={0}
                value={searchText}
                onChange={setSearchText}
              />
            )}
          </TableToolbar>
        }
      />
      <div className="space-y-3">
        {isEmptyWithoutSearch ? (
          <EmptyState
            icon={FolderGit2}
            title={projectText("UI_NO_REPOSITORIES_YET")}
            description={projectText("UI_ADD_YOUR_FIRST_REPOSITORY_TO_GET_STARTED")}
          />
        ) : (
          <Card className="overflow-hidden p-0">
            <CardContent className="[&_[data-table-container]]:rounded-none [&_[data-table-container]]:shadow-none">
              <Table aria-label={projectText("UI_PROJECT_REPOSITORIES")}>
                <TableHeader>
                  <TableRow className="hover:bg-transparent">
                    {table
                      .getHeaderGroups()
                      .map((headerGroup) =>
                        headerGroup.headers.map((header) => (
                          <TableHead key={header.id}>
                            {header.isPlaceholder
                              ? null
                              : flexRender(header.column.columnDef.header, header.getContext())}
                          </TableHead>
                        )),
                      )}
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {isLoadingAssets ? (
                    <TableRowsSkeleton
                      columns={table.getVisibleLeafColumns().length}
                      actions={table.getVisibleLeafColumns().at(-1)?.id === "actions"}
                    />
                  ) : !pageResources.length ? (
                    <TableRow>
                      <TableCell
                        colSpan={columns.length}
                        className="h-24 text-center text-sm text-muted-foreground md:text-base"
                      >
                        {isFetchingAssets
                          ? projectText("UI_LOADING_REPOSITORIES")
                          : projectText("UI_NO_REPOSITORIES_FOUND")}
                      </TableCell>
                    </TableRow>
                  ) : (
                    table.getRowModel().rows.map((row) => (
                      <TableRow key={row.id} className="text-sm">
                        {row.getVisibleCells().map((cell) => (
                          <TableCell key={cell.id}>
                            {flexRender(cell.column.columnDef.cell, cell.getContext())}
                          </TableCell>
                        ))}
                      </TableRow>
                    ))
                  )}
                </TableBody>
              </Table>
              {totalCount > pageSize && (
                <div className="flex flex-wrap items-center justify-end gap-3 border-t border-border/60 px-5 py-3">
                  <Pagination
                    page={pageNumber}
                    onChange={onPageChangeHandler}
                    totalCount={totalCount}
                    pageSize={pageSize}
                  />
                </div>
              )}
            </CardContent>
          </Card>
        )}
      </div>
      {repositoryModals}
    </main>
  );
};
