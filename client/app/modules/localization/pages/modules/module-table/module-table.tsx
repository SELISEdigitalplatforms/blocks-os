import { useMemo, useState } from "react";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { useNavigate } from "react-router";
import { Plus, Pencil, Tag, Trash, EllipsisVertical } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { LocalizationTransferActions } from "@/modules/localization/components/localization-transfer/localization-transfer-actions";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import NewModule from "@/modules/localization/components/modals/new-module/new-module";
import EditModule from "@/modules/localization/components/modals/edit-module/edit-module";
import TagGlossaryModal from "@/modules/localization/components/modals/tag-glossary-modal/tag-glossary-modal";
import DeleteModuleModal from "@/modules/localization/components/modals/delete-module-modal/delete-module-modal";
import {
  useGetLanguageModules,
  usePrefetchModuleKeyCount,
} from "@/modules/localization/hooks/use-language-manager";
import { IModuleGets } from "@/modules/localization/models/language";
import { FilterControls } from "@/modules/localization/components/shared/filter-toolbar";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { userLookupService } from "@/modules/localization/services/user-lookup.service";
import { useCurrentUser } from "@/modules/localization/hooks/use-user-lookup";
import { cn } from "@/lib/utils";
import {
  MODULE_BADGE_BASE_CLASS,
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";
import { getPageSizeOptions } from "../../language-table/language-table.utils";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { useT, type TFunction } from "@seliseblocks/genesis-os/i18n";

const compareStrings = (a: string, b: string): number => {
  if (a < b) return -1;
  if (a > b) return 1;
  return 0;
};

const getDisplayNamePart = (value: string | null | undefined): string | null => {
  if (typeof value === "string" && value.trim()) {
    return value.trim();
  }
  return null;
};

const getUserDisplayNameFromUser = (
  user:
    | {
        firstName: string | null;
        lastName: string | null;
        email: string | null;
        userName: string | null;
      }
    | null
    | undefined,
): string => {
  if (!user) return "—";

  const firstName = getDisplayNamePart(user.firstName);
  const lastName = getDisplayNamePart(user.lastName);
  const fullName = firstName && lastName ? `${firstName} ${lastName}` : null;

  return fullName ?? getDisplayNamePart(user.email) ?? getDisplayNamePart(user.userName) ?? "—";
};

interface RenderModuleRowsParams {
  modules: IModuleGets[];
  moduleBadgeColors: ReadonlyMap<string, string>;
  getUserDisplayNameById: (userId: string | null) => string;
  isUserLoading: (userId: string | null) => boolean;
  scoped: (path: string) => string;
  navigate: (path: string) => void | Promise<void>;
  searchText: string;
  t: TFunction;
  selectedIds: ReadonlySet<string>;
  onToggleModule: (itemId: string, checked: boolean) => void;
  onEditModule: (module: IModuleGets) => void;
  onTagGlossaryModule: (module: IModuleGets) => void;
  onDeleteModule: (module: IModuleGets) => void;
  onRowMenuOpen: (module: IModuleGets) => void;
}

function renderModuleRows({
  modules,
  moduleBadgeColors,
  getUserDisplayNameById,
  isUserLoading,
  scoped,
  navigate,
  searchText,
  t,
  selectedIds,
  onToggleModule,
  onEditModule,
  onTagGlossaryModule,
  onDeleteModule,
  onRowMenuOpen,
}: RenderModuleRowsParams) {
  if (modules.length === 0) {
    return (
      <TableRow>
        <TableCell colSpan={5} className="h-24 text-center">
          {searchText ? t("MODULE_TABLE.NO_MATCH") : t("MODULE_TABLE.EMPTY")}
        </TableCell>
      </TableRow>
    );
  }

  return modules.map((module) => (
    <TableRow
      key={module.itemId}
      isHoverable
      className="font-normal text-medium-emphasis"
      data-state={selectedIds.has(module.itemId) ? "selected" : undefined}
      onClick={() => navigate(scoped(`services/modules/${module.itemId}`))}
    >
      {/* A click in the select cell only toggles its checkbox; it never opens the module. */}
      <TableCell onClick={(e) => e.stopPropagation()}>
        <Checkbox
          aria-label={t("MODULE_TABLE.SELECT_ROW_ARIA", { name: module.moduleName })}
          checked={selectedIds.has(module.itemId)}
          onCheckedChange={(value) => onToggleModule(module.itemId, value === true)}
        />
      </TableCell>
      <TableCell className="truncate">
        <span
          className={cn(
            MODULE_BADGE_BASE_CLASS,
            getModuleBadgeColorClass(module.itemId, moduleBadgeColors),
          )}
        >
          {module.moduleName}
        </span>
      </TableCell>
      <TableCell className="truncate">
        {isUserLoading(module.createdBy) ? (
          <Skeleton className="h-6 w-full rounded" />
        ) : (
          getUserDisplayNameById(module.createdBy)
        )}
      </TableCell>
      <TableCell className="whitespace-nowrap">
        {module.createDate ? new Date(module.createDate).toLocaleDateString() : "—"}
      </TableCell>
      <TableCell className="text-center">
        <RowActionsCell
          onEdit={() => onEditModule(module)}
          onTagGlossary={() => onTagGlossaryModule(module)}
          onDelete={() => onDeleteModule(module)}
          onMenuOpen={() => onRowMenuOpen(module)}
        />
      </TableCell>
    </TableRow>
  ));
}

// Memoized RowActionsCell component to avoid unnecessary re-renders
const RowActionsCell = ({
  onEdit,
  onTagGlossary,
  onDelete,
  onMenuOpen,
}: {
  onEdit: () => void;
  onTagGlossary: () => void;
  onDelete: () => void;
  onMenuOpen: () => void;
}) => {
  const { t } = useT("localization.modules");
  const canManage = useCan()("modules", "manage");
  if (!canManage) return null;
  return (
    <DropdownMenu modal={false} onOpenChange={(open) => open && onMenuOpen()}>
      <DropdownMenuTrigger asChild>
        <Button
          variant="ghost"
          className="h-8 w-8 p-0"
          onClick={(e) => e.stopPropagation()}
          onPointerDown={(e) => e.stopPropagation()}
          onKeyDown={(e) => e.stopPropagation()}
        >
          <EllipsisVertical width={20} height={20} />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" onClick={(e) => e.stopPropagation()}>
        <DropdownMenuItem
          className="cursor-pointer"
          onClick={(e) => {
            e.preventDefault();
            onEdit();
          }}
        >
          <Pencil className="mr-2 h-4 w-4" />
          <span>{t("common:EDIT")}</span>
        </DropdownMenuItem>
        <DropdownMenuItem
          className="cursor-pointer"
          onClick={(e) => {
            e.preventDefault();
            onTagGlossary();
          }}
        >
          <Tag className="mr-2 h-4 w-4" />
          <span>{t("MODULE_TABLE.TAG_GLOSSARY")}</span>
        </DropdownMenuItem>
        <DropdownMenuItem
          className="cursor-pointer text-error"
          onClick={(e) => {
            e.preventDefault();
            onDelete();
          }}
        >
          <Trash className="mr-2 h-4 w-4" />
          <span>{t("common:DELETE")}</span>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
};

export function ModuleTable() {
  const { t } = useT("localization.modules");
  // Import/export, new module, edit, tagging glossary terms and delete need `modules::manage` (SPEC37 H13).
  const canManage = useCan()("modules", "manage");
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { isLoading: isModulesLoading, data: modulesData, refetch } = useGetLanguageModules();
  const { data: currentUser, isLoading: isCurrentUserLoading } = useCurrentUser();
  const [isNewModuleDialogOpen, setIsNewModuleDialogOpen] = useState(false);
  const [editTarget, setEditTarget] = useState<IModuleGets | null>(null);
  const [tagTarget, setTagTarget] = useState<IModuleGets | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<IModuleGets | null>(null);
  // Opening a row menu fetches that module's key count, so the Delete module dialog usually opens with it.
  const prefetchModuleKeyCount = usePrefetchModuleKeyCount();

  // Pagination state
  const [pageNumber, setPageNumber] = useState(0);
  const [pageSize, setPageSize] = useState(10);

  const onPageChangeHandler = (newPageNumber: number) => {
    setPageNumber(newPageNumber);
  };

  const onPageSizeChangeHandler = (newPageSize: number) => {
    setPageSize(newPageSize);
    setPageNumber(0);
  };

  // Extract unique createdBy user IDs from modules
  const uniqueCreatedByIds = useMemo(() => {
    if (!modulesData) return [];
    const ids = new Set<string>();
    modulesData.forEach((module) => {
      if (module.createdBy) {
        ids.add(module.createdBy);
      }
    });
    return Array.from(ids);
  }, [modulesData]);

  const { data: userMap, isLoading: isUsersLoading } = useQuery({
    queryKey: ["module-users", [...uniqueCreatedByIds].sort(compareStrings)],
    queryFn: async () => {
      return userLookupService.getUsersByIds(uniqueCreatedByIds);
    },
    enabled: uniqueCreatedByIds.length > 0,
    staleTime: Infinity,
  });

  const isUserLoading = (userId: string | null): boolean =>
    userId ? isUsersLoading : !!isCurrentUserLoading;

  const getUserDisplayNameById = (userId: string | null): string => {
    const user = userId ? userMap?.[userId] : currentUser;
    const resolvedUser = user ?? (currentUser?.itemId === userId ? currentUser : undefined);
    return getUserDisplayNameFromUser(resolvedUser);
  };

  const [searchValue, setSearchValue] = useState("");

  const onSearchChangeHandler = (value: string) => {
    setSearchValue(value);
    setPageNumber(0);
  };

  const filteredModules = useMemo(() => {
    if (!modulesData) return [];
    if (!searchValue.trim()) return modulesData;
    const search = searchValue.toLowerCase();
    return modulesData.filter(
      (module) =>
        module.moduleName.toLowerCase().includes(search) ||
        module.name?.toLowerCase().includes(search),
    );
  }, [modulesData, searchValue]);

  // Paginated modules based on current page and page size
  // Built from the full list, not the filtered page, so search and paging never change a module's colour.
  const moduleBadgeColors = useMemo(() => buildModuleBadgeColorMap(modulesData), [modulesData]);

  const paginatedModules = useMemo(() => {
    const startIndex = pageNumber * pageSize;
    return filteredModules.slice(startIndex, startIndex + pageSize);
  }, [filteredModules, pageNumber, pageSize]);

  const totalCount = filteredModules.length;
  const isUnfilteredEmpty =
    !isModulesLoading && searchValue.length === 0 && (modulesData?.length ?? 0) === 0;
  const pageSizeOptions = useMemo(() => getPageSizeOptions(totalCount), [totalCount]);

  // Ticked modules are exported instead of all; they stay ticked across search and paging, and a module
  // that is gone is dropped.
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set());
  const exportIds = useMemo(() => {
    const moduleIds = new Set((modulesData ?? []).map((module) => module.itemId));
    return [...selectedIds].filter((id) => moduleIds.has(id));
  }, [modulesData, selectedIds]);

  const toggleModule = (itemId: string, checked: boolean) => {
    setSelectedIds((current) => {
      const next = new Set(current);
      if (checked) next.add(itemId);
      else next.delete(itemId);
      return next;
    });
  };

  const shownSelected = paginatedModules.filter((module) => selectedIds.has(module.itemId)).length;
  const allShownSelected = paginatedModules.length > 0 && shownSelected === paginatedModules.length;

  const handleSelectAll = (checked: boolean | "indeterminate") => {
    setSelectedIds((current) => {
      const next = new Set(current);
      for (const module of paginatedModules) {
        if (checked === true) next.add(module.itemId);
        else next.delete(module.itemId);
      }
      return next;
    });
  };

  const handleNewModuleClick = () => {
    setIsNewModuleDialogOpen(true);
  };

  return (
    <main className="flex flex-col">
      <div className="flex w-full flex-col">
        <div className="flex w-full justify-between text-high-emphasis">
          <div className="item-center flex gap-2">
            <h3 className="text-2xl font-bold tracking-tight">{t("MODULE_TABLE.TITLE")}</h3>
          </div>
          <div className="flex items-center gap-2">
            {canManage && (
              <LocalizationTransferActions
                selectedIds={exportIds}
                onExported={() => setSelectedIds(new Set())}
              />
            )}
            {canManage && (
              <Button
                size="default"
                variant="default"
                className="bg-primary text-primary-foreground shadow-none"
                onClick={handleNewModuleClick}
              >
                <Plus className="h-5 w-5 lg:mr-2" />
                <span className="sr-only lg:not-sr-only">{t("MODULE_TABLE.NEW_MODULE")}</span>
              </Button>
            )}
          </div>
        </div>

        <Card className="mt-[18px] rounded shadow-none md:mt-[24px]">
          <CardHeader>
            <CardTitle className="text-xl text-high-emphasis">
              {t("MODULE_TABLE.CARD_TITLE")}
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="mb-4 flex items-center gap-4">
              <div className="w-full sm:w-[300px]">
                <FilterControls.SearchInput
                  value={searchValue}
                  onChange={onSearchChangeHandler}
                  placeholder={t("MODULE_TABLE.SEARCH_PLACEHOLDER")}
                  className="h-9 w-full"
                  disabled={isUnfilteredEmpty}
                />
              </div>
            </div>
            <div className="w-full overflow-x-auto">
              <Table className="min-w-[720px] table-fixed text-sm lg:min-w-0">
                <TableHeader>
                  <TableRow className="border-none hover:bg-transparent">
                    <TableHead className="w-[48px]">
                      <Checkbox
                        aria-label={t("MODULE_TABLE.SELECT_ALL_ARIA")}
                        checked={allShownSelected || (shownSelected > 0 && "indeterminate")}
                        disabled={isModulesLoading || paginatedModules.length === 0}
                        onCheckedChange={handleSelectAll}
                      />
                    </TableHead>
                    <TableHead className="w-[220px] font-bold text-medium-emphasis">
                      {t("MODULE_TABLE.COLUMN_MODULE_NAME")}
                    </TableHead>
                    <TableHead className="w-[220px] font-bold text-medium-emphasis">
                      {t("MODULE_TABLE.COLUMN_CREATED_BY")}
                    </TableHead>
                    <TableHead className="w-[180px] font-bold text-medium-emphasis">
                      {t("MODULE_TABLE.COLUMN_CREATED_DATE")}
                    </TableHead>
                    <TableHead className="w-[100px] font-bold text-medium-emphasis">
                      {t("common:ACTIONS")}
                    </TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {isModulesLoading
                    ? Array.from({ length: pageSize }).map((_, index) => (
                        <TableRow key={index}>
                          {[1, 2, 3, 4, 5].map((_, colIndex) => (
                            <TableCell key={colIndex}>
                              <Skeleton className="h-6 w-full rounded" />
                            </TableCell>
                          ))}
                        </TableRow>
                      ))
                    : renderModuleRows({
                        modules: paginatedModules,
                        moduleBadgeColors,
                        getUserDisplayNameById,
                        isUserLoading,
                        scoped,
                        navigate,
                        searchText: searchValue,
                        t,
                        selectedIds,
                        onToggleModule: toggleModule,
                        onEditModule: setEditTarget,
                        onTagGlossaryModule: setTagTarget,
                        onDeleteModule: setDeleteTarget,
                        onRowMenuOpen: (m) => prefetchModuleKeyCount(m.itemId),
                      })}
                </TableBody>
              </Table>
            </div>
            {totalCount > 0 && (
              <div
                className={`mt-5 flex min-h-10 items-center md:justify-end ${isModulesLoading ? "invisible pointer-events-none" : ""}`}
                aria-hidden={isModulesLoading || undefined}
              >
                <Pagination
                  page={pageNumber}
                  pageSize={pageSize}
                  totalCount={totalCount}
                  pageSizeOptions={pageSizeOptions}
                  onChange={onPageChangeHandler}
                  onPageSizeChange={onPageSizeChangeHandler}
                />
              </div>
            )}
          </CardContent>
        </Card>

        <Dialog open={isNewModuleDialogOpen} onOpenChange={setIsNewModuleDialogOpen}>
          <NewModule
            onClose={() => {
              setIsNewModuleDialogOpen(false);
              refetch().then(() => {
                queryClient.invalidateQueries({
                  queryKey: ["module-users"],
                });
              });
            }}
          />
        </Dialog>

        {/* Edit Module Dialog */}
        <Dialog open={!!editTarget} onOpenChange={(open) => !open && setEditTarget(null)}>
          {editTarget && <EditModule module={editTarget} onClose={() => setEditTarget(null)} />}
        </Dialog>

        {/* Tag Glossary Dialog */}
        <Dialog open={!!tagTarget} onOpenChange={(open) => !open && setTagTarget(null)}>
          {tagTarget && <TagGlossaryModal module={tagTarget} onClose={() => setTagTarget(null)} />}
        </Dialog>

        {/* Delete Module Dialog — offers every module as a move target, regardless of search */}
        <Dialog open={!!deleteTarget} onOpenChange={(open) => !open && setDeleteTarget(null)}>
          {deleteTarget && (
            <DeleteModuleModal
              module={deleteTarget}
              modules={modulesData ?? []}
              onClose={() => setDeleteTarget(null)}
            />
          )}
        </Dialog>
      </div>
    </main>
  );
}
