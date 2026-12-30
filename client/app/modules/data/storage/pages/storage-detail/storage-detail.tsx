"use client";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { FilterChangeHandler, FilterToolbar } from "@/components/filter-toolbar";
import {
  Breadcrumb,
  BreadcrumbItem,
  BreadcrumbLink,
  BreadcrumbList,
  BreadcrumbPage,
  BreadcrumbSeparator,
} from "@/components/ui-kits/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { ScrollArea } from "@/components/ui-kits/scroll-area/scroll-area";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { useStoragePath } from "@/modules/data/hooks/use-scoped-path";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { getAreaSwaggerUrl } from "@/lib/area-swagger";
import { CreateDmsNewDirectory } from "@/modules/data/storage/components/create-new-directory-modal/create-dms-new-directory";
import { FilePreviewModal } from "@/modules/data/storage/components/file-preview-modal";
import { UploadDmsFileModal } from "@/modules/data/storage/components/upload-dms-file-modal";
import { useDeleteFile, useLazyGetFile } from "@/modules/data/storage/hooks/use-storage-file";
import {
  useDeleteDmsDirectory,
  useDmsChildren,
  useDmsDirectory,
} from "@/modules/data/storage/hooks/use-dms";
import { FileVersionsDrawer } from "@/modules/data/storage/components/file-versions-drawer/file-versions-drawer";
import { ManageAccessModal } from "@/modules/data/storage/components/manage-access-modal/manage-access-modal";
import {
  MoveCopyDialog,
  MoveCopyMode,
} from "@/modules/data/storage/components/move-copy-dialog/move-copy-dialog";
import { RenameDirectoryDialog } from "@/modules/data/storage/components/rename-directory-dialog";
import { RenameFileDialog } from "@/modules/data/storage/components/rename-file-dialog";
import { SelectionBar } from "@/modules/data/storage/components/selection-bar/selection-bar";
import { ShareObjectsModal } from "@/modules/data/storage/components/share-objects-modal/share-objects-modal";
import { MAX_SHARE_ITEMS } from "@/modules/data/storage/constants/share.constant";
import {
  ItemCheckbox,
  SelectAllCheckbox,
} from "@/modules/data/storage/components/selection-bar/item-checkbox";
import { useItemSelection } from "@/modules/data/storage/hooks/use-item-selection";
import { useZipDownloadStore } from "@/modules/data/storage/store/use-zip-download-store";
import {
  DmsFileItem,
  DmsDirectoryItem,
  DmsItem,
  DmsPermissionFlags,
} from "@/modules/data/storage/models/dms.model";
import {
  canAddToDirectory,
  itemActions,
  storageMenuAccess,
  type StorageMenuAccess,
} from "@/modules/data/storage/utils/permission-actions";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { getStorageDisplayName } from "@/modules/data/storage/utils/storage-provider";
import { DmsItemType, IDmsFileAndDirectoryInfo } from "@/modules/data/storage/models/storage.model";
import { useProjectStore, type TFunction } from "@seliseblocks/genesis-os";

import {
  Download,
  FileText,
  Folder as Directory,
  FolderPlus as DirectoryPlus,
  Image as ImageIcon,
  LayoutGrid,
  List,
  MoreVertical,
  Music,
  Plus,
  Trash2,
  Upload,
  Video,
} from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import { useGetStorageConfigurations } from "@/modules/data/storage/hooks/use-storage-configuration";
import {
  FileGridSkeleton,
  FileListSkeleton,
  DirectoryGridSkeleton,
  DirectoryListSkeleton,
} from "@/modules/data/storage/pages/storage-detail/storage-detail-skeleton";
import { useT } from "@seliseblocks/genesis-os/i18n";

const STORAGE_DETAIL_MORE_OPTIONS = "STORAGE_DETAIL.MORE_OPTIONS";

type FilterValues = {
  search: string;
  lastModified: string;
  fileType: string[];
};

function getPreviewUrl(response: unknown): string | null {
  if (!response || typeof response !== "object") {
    return null;
  }

  const value = response as { url?: unknown; Url?: unknown; downloadUrl?: unknown };
  const url = value.url ?? value.Url ?? value.downloadUrl;

  return typeof url === "string" && url.trim() ? url : null;
}

const getFileIcon = (extension: string, size: "sm" | "lg" = "lg") => {
  const sizeClass = size === "sm" ? "h-5 w-5" : "h-10 w-10";
  const ext = extension?.toLowerCase() || "";

  if (ext === ".pdf") {
    return <FileText className={`${sizeClass} text-blue-500`} />;
  } else if ([".jpg", ".jpeg", ".png", ".gif", ".svg", ".webp"].includes(ext)) {
    return <ImageIcon className={`${sizeClass} text-cyan-500`} />;
  } else if ([".mp4", ".avi", ".mov", ".wmv", ".flv", ".mkv"].includes(ext)) {
    return <Video className={`${sizeClass} text-purple-500`} />;
  } else if ([".mp3", ".wav", ".flac", ".aac", ".ogg"].includes(ext)) {
    return <Music className={`${sizeClass} text-blue-400`} />;
  } else if ([".xlsx", ".xls", ".csv"].includes(ext)) {
    return <FileText className={`${sizeClass} text-green-500`} />;
  } else {
    return <FileText className={`${sizeClass} text-gray-500`} />;
  }
};

type BreadcrumbItem = {
  id: string;
  name: string;
};

/** Why Share is off for this selection, or undefined when it can be shared. */
const shareDisabledReasonFor = (
  count: number,
  selectedItems: DmsItem[],
  t: TFunction,
  menu: StorageMenuAccess,
): string | undefined => {
  if (count > MAX_SHARE_ITEMS)
    return t("STORAGE_DETAIL.SHARE_UP_TO_ITEMS_AT_A_TIME", { max: MAX_SHARE_ITEMS });
  if (selectedItems.some((item) => !itemActions(item, menu).canManageAccess)) {
    return t("STORAGE_DETAIL.CANT_MANAGE_ACCESS_ON_SOME_ITEMS");
  }
  return undefined;
};

const PREVIEW_IMAGE_EXTENSIONS = new Set([".jpg", ".jpeg", ".png", ".gif", ".svg", ".webp"]);

/** The big icon in a grid card: images show their extension, PDFs a labelled icon, the rest the plain icon. */
function FileGridPreview({
  extension,
  pdfLabel,
}: Readonly<{ extension: string; pdfLabel: string }>) {
  const ext = extension?.toLowerCase() || "";
  if (PREVIEW_IMAGE_EXTENSIONS.has(ext)) {
    return (
      <div className="flex flex-col items-center justify-center space-y-2">
        {getFileIcon(extension)}
        <span className="text-xs text-muted-foreground">{extension}</span>
      </div>
    );
  }
  if (ext === ".pdf") {
    return (
      <div className="flex flex-col items-center justify-center space-y-2">
        <FileText className="h-12 w-12 text-blue-500" />
        <span className="text-xs text-muted-foreground">{pdfLabel}</span>
      </div>
    );
  }
  return getFileIcon(extension);
}

/**
 * The listing rows the render tree below already expects, plus the per-item
 * permission flags the new endpoints return.
 *
 * The DMS listing is mapped onto the legacy row shape rather than the render
 * tree being rewritten around the new model. The fields it reads are the same
 * eight either way, and a rename sweep across 600 lines of grid and list markup
 * would risk far more than it would clarify. `fileStorageId` becomes the item id
 * because the item id is the storage object key prefix in the new model.
 */
type ListRow = IDmsFileAndDirectoryInfo & { permissions?: DmsPermissionFlags };

const toRow = (item: DmsItem): ListRow => ({
  parentId: item.parentDirectoryId ?? "",
  type: item.type === "directory" ? DmsItemType.Directory : DmsItemType.File,
  name: item.name,
  fileStorageId: item.itemId,
  extension: (item as DmsFileItem).extension ?? "",
  sizeInBytes: String((item as DmsFileItem).sizeInBytes ?? ""),
  version: (item as DmsFileItem).currentVersion ?? 0,
  description: (item as DmsDirectoryItem).description ?? "",
  itemId: item.itemId,
  // Older data can predate LastUpdatedDate. Display its creation date instead of
  // passing an empty timestamp to Date and rendering the Unix-epoch-like 1/1/1.
  lastUpdatedDate: item.lastUpdatedDate ?? item.createdDate ?? "",
  permissions: item.permissions,
});

export function StorageDetail() {
  const { t } = useT("data.storage");
  // SPEC37 H13: the member's Storage operations narrow what each item's own flags allow.
  const menuAccess = storageMenuAccess(useCan());
  const navigate = useNavigate();
  const storagePath = useStoragePath();
  // URL state is re-read from window.location on every render on purpose: memoising params would freeze it
  // to the first render's URL, because window.location is not a React dependency.
  // eslint-disable-next-line react-hooks/exhaustive-deps -- see above; the breadcrumb memo must re-read the URL each render.
  const params = new URLSearchParams(window.location.search);
  const storageId = params.get("id") as string;
  const projectKey = useProjectStore().selectedProject?.tenantId || "";
  const [isDeleteModalOpen, setIsDeleteModalOpen] = useState<boolean>(false);
  const [isDeleteDirectoryModalOpen, setIsDeleteDirectoryModalOpen] = useState<boolean>(false);
  const [selectedFileId, setSelectedFileId] = useState<string | null>(null);
  const [selectedDirectoryId, setSelectedDirectoryId] = useState<string | null>(null);

  // Derive directory navigation state from URL
  const currentParentId = params.get("directoryId") || "";
  const breadcrumbPath: BreadcrumbItem[] = useMemo(() => {
    const pathParam = params.get("path");
    if (!pathParam) return [];
    try {
      return JSON.parse(decodeURIComponent(pathParam));
    } catch {
      return [];
    }
  }, [params]);

  const [viewMode, setViewMode] = useState<"grid" | "list">("grid");
  const [filters, setFilters] = useState<FilterValues>({
    search: "",
    lastModified: "",
    fileType: [],
  });
  const [isUploadModalOpen, setIsUploadModalOpen] = useState(false);
  const [accessItem, setAccessItem] = useState<DmsItem | null>(null);
  const [isShareOpen, setIsShareOpen] = useState(false);
  const [versionsFile, setVersionsFile] = useState<DmsItem | null>(null);
  const [transfer, setTransfer] = useState<{ item: DmsItem; mode: MoveCopyMode } | null>(null);
  const [renameDirectory, setRenameDirectory] = useState<DmsDirectoryItem | null>(null);
  const [renameFile, setRenameFile] = useState<DmsFileItem | null>(null);
  const [isCreateDirectoryModalOpen, setIsCreateDirectoryModalOpen] = useState(false);
  const [isPreviewModalOpen, setIsPreviewModalOpen] = useState(false);
  const [selectedFile, setSelectedFile] = useState<IDmsFileAndDirectoryInfo | null>(null);
  const [filePreviewUrl, setFilePreviewUrl] = useState<string | null>(null);
  const [isLoadingPreview, setIsLoadingPreview] = useState(false);

  const { data: configurations, isLoading } = useGetStorageConfigurations();

  // Cursor pagination: pages are followed while the server reports hasMore,
  // and the search term is passed down rather than filtered on the client, so a
  // directory with more items than one page still searches its whole contents.
  const childrenQuery = useDmsChildren(currentParentId || undefined, {
    search: filters.search || undefined,
  });
  const isDmsLoading = childrenQuery.isLoading;

  const { data: currentDirectory } = useDmsDirectory(currentParentId || undefined);
  const { mutateAsync: deleteDirectoryItem, isPending: deleteDirectoryPending } =
    useDeleteDmsDirectory();
  // Files are removed through the file endpoint, not the directory one. Routing a
  // file id at DeleteDirectory would simply not find a directory with that id.
  const { mutateAsync: deleteFile, isPending: deleteFilePending } = useDeleteFile();
  const { fetchFile } = useLazyGetFile();

  const rows = useMemo(
    () => (childrenQuery.data?.pages.flatMap((page) => page.items) ?? []).map(toRow),
    [childrenQuery.data],
  );

  const dmsItemsById = useMemo(() => {
    const map = new Map<string, DmsItem>();
    (childrenQuery.data?.pages.flatMap((page) => page.items) ?? []).forEach((item) =>
      map.set(item.itemId, item),
    );
    return map;
  }, [childrenQuery.data]);

  const totalChildCount = childrenQuery.data?.pages[0]?.totalChildCount ?? 0;
  const canAddHere = canAddToDirectory(currentDirectory ?? undefined, menuAccess);

  const storage = useMemo(() => {
    if (!Array.isArray(configurations)) {
      return undefined;
    }
    return configurations.find((config) => config.itemId === storageId);
  }, [configurations, storageId]);

  // A selection belongs to one listing: opening another folder or searching drops it.
  const selection = useItemSelection(`${currentParentId}|${filters.search}`);
  const startZip = useZipDownloadStore((state) => state.start);

  const handleDownloadSelection = async () => {
    const outcome = await startZip({
      fileIds: [...selection.fileIds],
      directoryIds: [...selection.directoryIds],
      configurationName: storage?.name,
    });
    // A zip that failed or was closed before it started keeps the selection, so it can be retried.
    if (outcome === "started") selection.clear();
  };

  // The selected rows in listing order, for the bulk share. The server shares all or
  // nothing, so Share is offered only when every selected item allows managing access
  // and the selection fits in one request.
  const selectedItems = [...dmsItemsById.values()].filter((item) =>
    selection.isSelected(item.itemId),
  );
  const shareDisabledReason = shareDisabledReasonFor(selection.count, selectedItems, t, menuAccess);

  // Helper to build URL with directory navigation params
  const buildDirectoryUrl = useCallback((directoryId: string, path: BreadcrumbItem[]) => {
    const params = new URLSearchParams(window.location.search);
    if (directoryId) {
      params.set("directoryId", directoryId);
      params.set("path", encodeURIComponent(JSON.stringify(path)));
    } else {
      params.delete("directoryId");
      params.delete("path");
    }
    return `?${params.toString()}`;
  }, []);

  // Handle directory click - navigate into directory using URL
  const handleDirectoryClick = (directory: IDmsFileAndDirectoryInfo) => {
    const newPath = [...breadcrumbPath, { id: directory.itemId, name: directory.name }];
    navigate(buildDirectoryUrl(directory.itemId, newPath));
  };

  // Handle breadcrumb click - navigate to specific directory level
  const handleBreadcrumbClick = (index: number) => {
    if (index === -1) {
      // Clicked on root (storage name)
      navigate(buildDirectoryUrl("", []));
    } else {
      // Clicked on a directory in the path
      const newPath = breadcrumbPath.slice(0, index + 1);
      navigate(buildDirectoryUrl(newPath[newPath.length - 1].id, newPath));
    }
  };

  // Handle file preview
  const handleFileClick = async (file: IDmsFileAndDirectoryInfo) => {
    setSelectedFile(file);
    setIsPreviewModalOpen(true);
    setIsLoadingPreview(true);
    setFilePreviewUrl(null);

    try {
      const response = await fetchFile({
        // DMS entries use fileStorageId for the underlying storage file. Older
        // entries can omit it, in which case itemId is the compatible fallback.
        itemId: file.fileStorageId || file.itemId,
        projectKey,
        configurationName: storage?.name,
      });

      const previewUrl = getPreviewUrl(response);
      if (!previewUrl) {
        throw new Error("The file preview URL was not returned.");
      }

      setFilePreviewUrl(previewUrl);
    } catch (error) {
      return showErrorToast({ errors: error });
    } finally {
      setIsLoadingPreview(false);
    }
  };

  const onChange: FilterChangeHandler<FilterValues> = (key, value) => {
    setFilters((prev) => ({
      ...prev,
      [key]: value,
    }));
  };

  const onReset = () => {
    setFilters({
      search: "",
      lastModified: "",
      fileType: [],
    });
  };

  const { directorys, files } = useMemo(() => {
    const directorysData: ListRow[] = [];
    const filesData: ListRow[] = [];

    rows.forEach((item) => {
      if (item.type === DmsItemType.Directory) {
        directorysData.push(item);
      } else {
        filesData.push(item);
      }
    });

    return { directorys: directorysData, files: filesData };
  }, [rows]);

  // The name search is applied server side now, so only the extension filter is
  // still narrowed here. Re-filtering by name locally would hide results the
  // server had already matched on a later page.
  const filteredDirectorys = directorys;

  const filteredFiles = useMemo(() => {
    if (filters.fileType.length === 0) {
      return files;
    }

    return files.filter((file) => {
      const fileType = file?.extension?.toLowerCase() || "";
      return filters.fileType.some((type) => fileType.includes(type));
    });
  }, [files, filters.fileType]);

  // What each list header's select-all covers: the rows loaded so far.
  const directorySelectables = useMemo(
    () => filteredDirectorys.map((row) => ({ id: row.itemId, kind: "directory" as const })),
    [filteredDirectorys],
  );
  const fileSelectables = useMemo(
    () => filteredFiles.map((row) => ({ id: row.itemId, kind: "file" as const })),
    [filteredFiles],
  );

  // Deleting is a soft delete: the item moves to the trash and can be restored
  // from there. The hooks invalidate both the children and the trash listings.
  const handleDeleteFile = async (id: string) => {
    try {
      const res = await deleteFile({
        fileId: id,
        configurationName: storage?.name,
        projectKey,
        // The server deletes for good when this is left out.
        permanent: false,
      });
      if (res.isSuccess) {
        showSuccessToast({ description: t("STORAGE_DETAIL.FILE_DELETED_SUCCESSFULLY") });
        childrenQuery.refetch();
      } else {
        showErrorToast({ errors: t("STORAGE_DETAIL.SOMETHING_WENT_WRONG") });
      }
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  // Directorys are soft-deleted: the directory moves to the trash and can be restored
  // from there, so the hook invalidates both the children and trash listings.
  const handleDeleteDirectory = async (id: string) => {
    try {
      await deleteDirectoryItem({ directoryId: id, permanent: false });
      showSuccessToast({ description: t("STORAGE_DETAIL.DIRECTORY_DELETED_SUCCESSFULLY") });
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  /**
   * The actions offered on one row, gated by the flags the listing returned.
   *
   * Rendered from a single place rather than repeated in each of the four menus
   * (directory and file, grid and list), so a permission rule cannot end up
   * enforced in three of them and forgotten in the fourth.
   */
  const renderRowMenu = (row: ListRow) => {
    const dmsItem = dmsItemsById.get(row.itemId);
    const actions = itemActions(row, menuAccess);
    const isDirectoryRow = row.type === DmsItemType.Directory;
    // Default directories (Cloud/Construct/etc) are seeded system roots: they anchor
    // the tree and shouldn't be moved, renamed or deleted from the UI.
    const isProtected =
      isDirectoryRow && (dmsItem as { isDefault?: boolean } | undefined)?.isDefault === true;

    return (
      <>
        {isDirectoryRow && actions.canDownload && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              void startZip({
                fileIds: [],
                directoryIds: [row.itemId],
                configurationName: storage?.name,
              });
            }}
            className="cursor-pointer"
          >
            <Download className="mr-2 h-4 w-4" />
            {t("STORAGE_DETAIL.DOWNLOAD_AS_ZIP")}
          </DropdownMenuItem>
        )}
        {dmsItem && !isDirectoryRow && actions.canViewVersions && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              setVersionsFile(dmsItem);
            }}
            className="cursor-pointer"
          >
            {t("STORAGE_DETAIL.VERSIONS")}
          </DropdownMenuItem>
        )}
        {dmsItem && actions.canMove && !isProtected && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              setTransfer({ item: dmsItem, mode: "move" });
            }}
            className="cursor-pointer"
          >
            {t("STORAGE_DETAIL.MOVE")}
          </DropdownMenuItem>
        )}
        {dmsItem && !isDirectoryRow && actions.canCopy && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              setTransfer({ item: dmsItem, mode: "copy" });
            }}
            className="cursor-pointer"
          >
            {t("common:COPY")}
          </DropdownMenuItem>
        )}
        {dmsItem && actions.canManageAccess && !isProtected && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              setAccessItem(dmsItem);
            }}
            className="cursor-pointer"
          >
            {t("STORAGE_DETAIL.MANAGE_ACCESS")}
          </DropdownMenuItem>
        )}
        {dmsItem && actions.canRename && !isProtected && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              if (isDirectoryRow) {
                setRenameDirectory(dmsItem as DmsDirectoryItem);
              } else {
                setRenameFile(dmsItem as DmsFileItem);
              }
            }}
            className="cursor-pointer"
          >
            {t("STORAGE_DETAIL.RENAME")}
          </DropdownMenuItem>
        )}
        {actions.canDelete && !isProtected && (
          <DropdownMenuItem
            onClick={(e) => {
              e.stopPropagation();
              if (isDirectoryRow) {
                setSelectedDirectoryId(row.itemId);
                setIsDeleteDirectoryModalOpen(true);
              } else {
                setSelectedFileId(row.itemId);
                setIsDeleteModalOpen(true);
              }
            }}
            className="cursor-pointer text-red-500"
          >
            {t("common:DELETE")}
          </DropdownMenuItem>
        )}
      </>
    );
  };

  if (isLoading) {
    return (
      <main className="flex flex-col">
        <div className="flex items-center justify-between">
          <Skeleton className="h-8 w-64" />
          <div className="flex items-center gap-2">
            <Skeleton className="h-9 w-24" />
            <Skeleton className="h-9 w-24" />
            <Skeleton className="h-9 w-24" />
          </div>
        </div>
        <div className="mt-6 rounded-sm border bg-card p-6">
          <Skeleton className="h-6 w-full" />
          <Skeleton className="mt-4 h-4 w-3/4" />
        </div>
      </main>
    );
  }

  if (!storage) {
    return (
      <main className="flex flex-col">
        <div className="flex items-center justify-between">
          <h1 className="text-2xl font-semibold">{t("STORAGE_DETAIL.STORAGE_DETAILS")}</h1>
        </div>
        <div className="mt-6 rounded-sm border bg-card p-6">
          <p className="text-muted-foreground">
            {t("STORAGE_DETAIL.STORAGE_CONFIGURATION_NOT_FOUND")}
          </p>
        </div>
      </main>
    );
  }

  // The configuration's name, or its provider label when the name is empty. Display only:
  // requests send `storage.name`.
  const storageDisplayName = getStorageDisplayName(storage);

  return (
    <main className="flex flex-col">
      {/* Breadcrumb */}
      <Breadcrumb className="mb-4">
        <BreadcrumbList>
          <BreadcrumbItem>
            <BreadcrumbLink
              asChild
              className="cursor-pointer"
              onClick={() => navigate(storagePath)}
            >
              <span className="text-foreground hover:text-foreground">
                {t("STORAGE_DETAIL.STORAGE")}
              </span>
            </BreadcrumbLink>
          </BreadcrumbItem>
          <BreadcrumbSeparator />
          <BreadcrumbItem>
            {breadcrumbPath.length > 0 ? (
              <BreadcrumbLink
                className="cursor-pointer text-foreground hover:text-foreground"
                onClick={() => handleBreadcrumbClick(-1)}
              >
                {storageDisplayName}
              </BreadcrumbLink>
            ) : (
              <BreadcrumbPage className="text-low-emphasis">{storageDisplayName}</BreadcrumbPage>
            )}
          </BreadcrumbItem>
          {breadcrumbPath.map((item, index) => (
            <span key={item.id} className="flex items-center">
              <BreadcrumbSeparator />
              <BreadcrumbItem>
                {index === breadcrumbPath.length - 1 ? (
                  <BreadcrumbPage className="text-low-emphasis">{item.name}</BreadcrumbPage>
                ) : (
                  <BreadcrumbLink
                    className="cursor-pointer text-foreground hover:text-foreground"
                    onClick={() => handleBreadcrumbClick(index)}
                  >
                    {item.name}
                  </BreadcrumbLink>
                )}
              </BreadcrumbItem>
            </span>
          ))}
        </BreadcrumbList>
      </Breadcrumb>

      {/* Header */}
      <div className="flex items-center justify-between">
        <div className="flex items-center gap-2">
          <h1 className="text-xl font-semibold">{storageDisplayName}</h1>
        </div>
        <div className="flex items-center gap-2">
          <Button
            variant="outline"
            size="sm"
            onClick={() => window.open(getAreaSwaggerUrl("data"), "_blank")}
          >
            {t("STORAGE_DETAIL.API_DOCS")}
          </Button>
          <Button asChild variant="outline" size="sm">
            <Link to={`${storagePath}/trash`}>
              <Trash2 className="mr-2 h-4 w-4" />
              {t("STORAGE_DETAIL.TRASH")}
            </Link>
          </Button>
          {/* <LogMenu link="/services/storage/logs" /> */}
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              {(currentParentId || storage.name !== "Default") && canAddHere && (
                <Button size="sm" className="bg-primary">
                  <Plus className="mr-2 h-4 w-4" />
                  {t("STORAGE_DETAIL.ADD_NEW")}
                </Button>
              )}
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              <DropdownMenuItem
                className="cursor-pointer"
                onClick={() => setIsUploadModalOpen(true)}
              >
                <Upload className="mr-2 h-4 w-4" />
                {t("STORAGE_DETAIL.UPLOAD_FILE")}
              </DropdownMenuItem>
              <DropdownMenuItem
                className="cursor-pointer"
                onClick={() => setIsCreateDirectoryModalOpen(true)}
              >
                <DirectoryPlus className="mr-2 h-4 w-4" />
                {t("STORAGE_DETAIL.CREATE_NEW_DIRECTORY")}
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
      </div>

      <div className="mt-6 flex h-[calc(100vh-180px)] flex-col overflow-hidden rounded-sm border bg-card">
        {/* Search and Filters */}
        {(totalChildCount > 0 || filters.search) && (
          <div className="p-3">
            <div className="-mb-3 flex items-center justify-between gap-4">
              <div className="flex-1">
                <FilterToolbar
                  filters={[
                    { key: "search", type: "SearchInput", label: t("common:SEARCH") },
                    // TODO: Implement Last Modified filter later
                    // {
                    //   key: "lastModified",
                    //   type: "Radio",
                    //   label: "Last modified",
                    //   props: {
                    //     options: [
                    //       { label: "All", value: "" },
                    //       { label: "Last Hour", value: "1h" },
                    //       { label: "Last 24 Hours", value: "24h" },
                    //       { label: "Last 7 Days", value: "7d" },
                    //       { label: "Last 30 Days", value: "30d" },
                    //     ],
                    //   },
                    // },
                    // TODO: Implement File Type filter later
                    // {
                    //   key: "fileType",
                    //   type: "MultiSelect",
                    //   label: "File type",
                    //   props: {
                    //     options: [
                    //       { label: "PDF", value: "pdf" },
                    //       { label: "Image", value: "image" },
                    //       { label: "Video", value: "video" },
                    //       { label: "Audio", value: "audio" },
                    //     ],
                    //   },
                    // },
                  ]}
                  values={filters}
                  defaultValues={{ search: "", lastModified: "", fileType: [] }}
                  onChange={onChange}
                  onReset={onReset}
                />
              </div>
              {totalChildCount > 0 && (
                <div className="flex items-center gap-1 rounded-md border p-1">
                  <Button
                    variant={viewMode === "list" ? "secondary" : "ghost"}
                    size="icon"
                    className="h-7 w-7"
                    onClick={() => setViewMode("list")}
                  >
                    <List className="h-4 w-4" />
                  </Button>
                  <Button
                    variant={viewMode === "grid" ? "secondary" : "ghost"}
                    size="icon"
                    className="h-7 w-7"
                    onClick={() => setViewMode("grid")}
                  >
                    <LayoutGrid className="h-4 w-4" />
                  </Button>
                </div>
              )}
            </div>
          </div>
        )}

        {selection.count > 0 && (
          <div className="px-3 pt-3">
            <SelectionBar
              count={selection.count}
              onShare={() => setIsShareOpen(true)}
              shareDisabledReason={shareDisabledReason}
              onDownload={handleDownloadSelection}
              onClear={selection.clear}
            />
          </div>
        )}

        <ScrollArea className="flex-1 overflow-auto p-3">
          {/* Directories */}
          <div className="mb-8">
            {isDmsLoading &&
              (viewMode === "grid" ? <DirectoryGridSkeleton /> : <DirectoryListSkeleton />)}
            {!isDmsLoading && viewMode === "grid" && (
              <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4">
                {filteredDirectorys.map((directory, index) => (
                  <div
                    key={`directory-${directory.fileStorageId}-${index}`}
                    role="button"
                    tabIndex={0}
                    className="group relative flex cursor-pointer items-center justify-between gap-2 rounded-lg border bg-background p-4 transition-colors hover:bg-accent"
                    onClick={() => handleDirectoryClick(directory)}
                    onKeyDown={(e) => {
                      if (e.key === "Enter" || e.key === " ") {
                        e.preventDefault();
                        handleDirectoryClick(directory);
                      }
                    }}
                  >
                    <ItemCheckbox
                      name={directory.name}
                      checked={selection.isSelected(directory.itemId)}
                      onToggle={() => selection.toggle(directory.itemId, "directory")}
                      revealOnHover={selection.count === 0}
                      className="absolute left-1 top-1"
                    />
                    <div className="flex min-w-0 flex-1 items-center gap-3">
                      <Directory className="h-5 w-5 shrink-0 text-yellow-500" />
                      <span className="truncate text-sm font-medium" title={directory.name}>
                        {directory.name}
                      </span>
                    </div>
                    <div className="opacity-100 sm:opacity-0 sm:group-hover:opacity-100 shrink-0 -mr-1">
                      <DropdownMenu>
                        <DropdownMenuTrigger asChild>
                          <Button
                            variant="ghost"
                            className="p-1 w-6 h-6 rounded-full hover:bg-gray-200 dark:hover:bg-gray-700 flex items-center justify-center"
                            aria-label={t(STORAGE_DETAIL_MORE_OPTIONS)}
                          >
                            <MoreVertical className="h-4 w-4" />
                          </Button>
                        </DropdownMenuTrigger>
                        <DropdownMenuContent align="end" className="rounded-none">
                          {renderRowMenu(directory)}
                        </DropdownMenuContent>
                      </DropdownMenu>
                    </div>
                  </div>
                ))}
              </div>
            )}
            {!isDmsLoading && viewMode !== "grid" && (
              <div className={`rounded-lg ${directorys.length > 0 && "border"} overflow-hidden`}>
                <Table className="w-full bg-background">
                  {filteredDirectorys.length > 0 && (
                    <TableHeader className="bg-muted/50">
                      <TableRow>
                        <TableHead className="w-px">
                          <SelectAllCheckbox
                            label={t("STORAGE_DETAIL.SELECT_ALL_FOLDERS")}
                            items={directorySelectables}
                            selection={selection}
                          />
                        </TableHead>
                        <TableHead>{t("common:NAME")}</TableHead>
                        <TableHead>{t("STORAGE_DETAIL.FILE_TYPE")}</TableHead>
                        <TableHead>{t("STORAGE_DETAIL.LAST_MODIFIED")}</TableHead>
                        <TableHead></TableHead>
                      </TableRow>
                    </TableHeader>
                  )}
                  <TableBody>
                    {filteredDirectorys.map((directory, index) => (
                      <TableRow
                        key={`directory-list-${directory.fileStorageId}-${index}`}
                        className="group cursor-pointer hover:bg-accent"
                        onClick={() => handleDirectoryClick(directory)}
                      >
                        <TableCell className="w-px">
                          <ItemCheckbox
                            name={directory.name}
                            checked={selection.isSelected(directory.itemId)}
                            onToggle={() => selection.toggle(directory.itemId, "directory")}
                          />
                        </TableCell>

                        {/* Directory Name */}
                        <TableCell className="flex items-center gap-3 min-w-0">
                          <Directory className="h-5 w-5 shrink-0 text-yellow-500" />
                          <span className="font-medium truncate max-w-[200px] min-w-0">
                            {directory.name}
                          </span>
                        </TableCell>

                        {/* Directory Type */}
                        <TableCell className="text-muted-foreground">
                          {t("STORAGE_DETAIL.DIRECTORY")}
                        </TableCell>

                        {/* Last Modified */}
                        <TableCell className="text-muted-foreground">
                          {directory.lastUpdatedDate
                            ? new Date(directory.lastUpdatedDate).toLocaleDateString()
                            : "-"}
                        </TableCell>

                        {/* Dropdown Icon*/}
                        <TableCell className="w-px">
                          <div className="opacity-0 group-hover:opacity-100 shrink-0">
                            <DropdownMenu>
                              <DropdownMenuTrigger asChild>
                                <Button
                                  variant="ghost"
                                  className="p-1 w-6 h-6 rounded-full hover:bg-gray-200 dark:hover:bg-gray-700 flex items-center justify-center"
                                  aria-label={t(STORAGE_DETAIL_MORE_OPTIONS)}
                                >
                                  <MoreVertical className="h-4 w-4" />
                                </Button>
                              </DropdownMenuTrigger>
                              <DropdownMenuContent align="end" className="rounded-none">
                                {renderRowMenu(directory)}
                              </DropdownMenuContent>
                            </DropdownMenu>
                          </div>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
          </div>

          {/* Files Section */}
          <div>
            {filteredFiles.length > 0 && (
              <h2 className="mb-4 text-base font-semibold">{t("STORAGE_DETAIL.FILES")}</h2>
            )}
            {isDmsLoading && (viewMode === "grid" ? <FileGridSkeleton /> : <FileListSkeleton />)}
            {!isDmsLoading && viewMode === "grid" && (
              <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 md:grid-cols-3 lg:grid-cols-4">
                {filteredFiles.map((file, index) => (
                  <div
                    key={`file-${file.fileStorageId}-${index}`}
                    role="button"
                    tabIndex={0}
                    className="group relative flex cursor-pointer flex-col rounded-lg border bg-background transition-colors hover:bg-accent"
                    onClick={() => handleFileClick(file)}
                    onKeyDown={(e) => {
                      if (e.key === "Enter" || e.key === " ") {
                        e.preventDefault();
                        handleFileClick(file);
                      }
                    }}
                  >
                    <ItemCheckbox
                      name={file.name}
                      checked={selection.isSelected(file.itemId)}
                      onToggle={() => selection.toggle(file.itemId, "file")}
                      revealOnHover={selection.count === 0}
                      className="absolute left-2 top-2"
                    />
                    {/* File Preview */}
                    <div className="flex h-40 items-center justify-center border-b bg-muted/30 p-4">
                      <FileGridPreview
                        extension={file.extension}
                        pdfLabel={t("STORAGE_DETAIL.PDF")}
                      />
                    </div>

                    {/* File Info */}
                    <div className="flex group w-full">
                      <div className="flex justify-between items-center gap-2 flex-1 min-w-0">
                        <div className="flex items-center gap-2 p-3 min-w-0">
                          {getFileIcon(file.extension, "sm")}
                          <span className="truncate text-sm font-medium min-w-0" title={file.name}>
                            {file.name}
                          </span>
                        </div>

                        <div className="opacity-100 sm:opacity-0 sm:group-hover:opacity-100 shrink-0 mr-3">
                          <DropdownMenu>
                            <DropdownMenuTrigger asChild>
                              <Button
                                variant="ghost"
                                className="p-1 w-6 h-6 rounded-full hover:bg-gray-200 dark:hover:bg-gray-700 flex items-center justify-center"
                                aria-label={t(STORAGE_DETAIL_MORE_OPTIONS)}
                              >
                                <MoreVertical className="h-4 w-4" />
                              </Button>
                            </DropdownMenuTrigger>
                            <DropdownMenuContent align="end" className="rounded-none">
                              {renderRowMenu(file)}
                            </DropdownMenuContent>
                          </DropdownMenu>
                        </div>
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            )}
            {!isDmsLoading && viewMode !== "grid" && (
              <div className={`rounded-lg ${files.length > 0 && "border"} overflow-hidden`}>
                <Table className="w-full bg-background">
                  {filteredFiles.length > 0 && (
                    <TableHeader className="bg-muted/50">
                      <TableRow>
                        <TableHead className="w-px">
                          <SelectAllCheckbox
                            label={t("STORAGE_DETAIL.SELECT_ALL_FILES")}
                            items={fileSelectables}
                            selection={selection}
                          />
                        </TableHead>
                        <TableHead>{t("common:NAME")}</TableHead>
                        <TableHead>{t("STORAGE_DETAIL.FILE_TYPE")}</TableHead>
                        <TableHead>{t("STORAGE_DETAIL.SIZE")}</TableHead>
                        <TableHead>{t("STORAGE_DETAIL.LAST_MODIFIED")}</TableHead>
                        <TableHead></TableHead>
                      </TableRow>
                    </TableHeader>
                  )}
                  <TableBody>
                    {filteredFiles.map((file, index) => (
                      <TableRow
                        key={`file-list-${file.fileStorageId}-${index}`}
                        className="group cursor-pointer hover:bg-accent"
                        onClick={() => handleFileClick(file)}
                      >
                        <TableCell className="w-px">
                          <ItemCheckbox
                            name={file.name}
                            checked={selection.isSelected(file.itemId)}
                            onToggle={() => selection.toggle(file.itemId, "file")}
                          />
                        </TableCell>
                        <TableCell className="flex items-center gap-3 min-w-0">
                          {getFileIcon(file.extension, "sm")}
                          <span className="font-medium truncate max-w-[200px] min-w-0">
                            {file.name}
                          </span>
                        </TableCell>
                        <TableCell className="text-muted-foreground">
                          {file.extension.toUpperCase().replace(".", "")}
                        </TableCell>
                        <TableCell className="text-muted-foreground">
                          {file.sizeInBytes !== null
                            ? `${(parseInt(file.sizeInBytes) / 1024).toFixed(2)} KB`
                            : "-"}
                        </TableCell>
                        <TableCell className="text-muted-foreground">
                          {file.lastUpdatedDate
                            ? new Date(file.lastUpdatedDate).toLocaleDateString()
                            : "-"}
                        </TableCell>

                        {/* Dropdown icon */}
                        <TableCell className="text-muted-foreground w-px">
                          <div className="opacity-0 group-hover:opacity-100 shrink-0">
                            <DropdownMenu>
                              <DropdownMenuTrigger asChild>
                                <Button
                                  variant="ghost"
                                  className="p-1 w-6 h-6 rounded-full hover:bg-gray-200 dark:hover:bg-gray-700 flex items-center justify-center"
                                  aria-label={t(STORAGE_DETAIL_MORE_OPTIONS)}
                                >
                                  <MoreVertical className="h-4 w-4" />
                                </Button>
                              </DropdownMenuTrigger>
                              <DropdownMenuContent align="end" className="rounded-none">
                                {renderRowMenu(file)}
                              </DropdownMenuContent>
                            </DropdownMenu>
                          </div>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
          </div>
        </ScrollArea>
        {!isDmsLoading && rows.length === 0 && (
          <div className="flex h-full items-center justify-center">
            <p className="text-muted-foreground">
              {t("STORAGE_DETAIL.NO_DIRECTORIES_AND_FILES_FOUND")}
            </p>
          </div>
        )}
        {childrenQuery.hasNextPage && (
          <div className="flex justify-center border-t p-3">
            <Button
              variant="outline"
              size="sm"
              onClick={() => childrenQuery.fetchNextPage()}
              disabled={childrenQuery.isFetchingNextPage}
            >
              {childrenQuery.isFetchingNextPage
                ? t("common:LOADING")
                : t("STORAGE_DETAIL.LOAD_MORE")}
            </Button>
          </div>
        )}
      </div>

      {isShareOpen && (
        <ShareObjectsModal
          open={isShareOpen}
          onOpenChange={setIsShareOpen}
          items={selectedItems.map((item) => ({ itemId: item.itemId, name: item.name }))}
          onShared={selection.clear}
        />
      )}

      {accessItem && (
        <ManageAccessModal
          open={!!accessItem}
          onOpenChange={(open) => !open && setAccessItem(null)}
          item={accessItem}
        />
      )}

      {versionsFile && (
        <FileVersionsDrawer
          open={!!versionsFile}
          onOpenChange={(open) => !open && setVersionsFile(null)}
          file={versionsFile}
        />
      )}

      {transfer && (
        <MoveCopyDialog
          open={!!transfer}
          onOpenChange={(open) => !open && setTransfer(null)}
          item={transfer.item}
          mode={transfer.mode}
          startDirectoryId={currentParentId || undefined}
        />
      )}

      <RenameDirectoryDialog
        open={!!renameDirectory}
        onOpenChange={(open) => !open && setRenameDirectory(null)}
        directory={renameDirectory}
        onDone={() => childrenQuery.refetch()}
      />

      <RenameFileDialog
        open={!!renameFile}
        onOpenChange={(open) => !open && setRenameFile(null)}
        file={renameFile}
        onDone={() => childrenQuery.refetch()}
      />

      {/* Upload Modal */}
      {storage && (
        <UploadDmsFileModal
          open={isUploadModalOpen}
          onOpenChange={setIsUploadModalOpen}
          name={storage.name}
          storageStrategy={storage.storageStrategy}
          parentId={currentParentId}
          dmsWorkspaceId={storageId}
          dmsWorkspaceName={storage.name}
          maxFileSizeInBytes={storage.maxFileSizeInBytes}
          onUploadSuccess={() => childrenQuery.refetch()}
        />
      )}

      {storage && (
        <CreateDmsNewDirectory
          open={isCreateDirectoryModalOpen}
          onOpenChange={setIsCreateDirectoryModalOpen}
          parentId={currentParentId}
          configurationName={storage.name}
          onSuccess={() => childrenQuery.refetch()}
        />
      )}

      <Dialog
        open={isDeleteModalOpen}
        onOpenChange={(open) => {
          if (!deleteFilePending) setIsDeleteModalOpen(open);
        }}
      >
        <ConfirmationModal
          data={{
            dialogTitle: t("STORAGE_DETAIL.DELETE_FILE"),
            dialogSubtitle: t("STORAGE_DETAIL.ARE_YOU_SURE_YOU_WANT_TO"),
          }}
          onConfirm={async () => {
            if (selectedFileId) {
              await handleDeleteFile(selectedFileId);
              setSelectedFileId(null);
              setIsDeleteModalOpen(false);
            }
          }}
          onCancel={() => {
            if (!deleteFilePending) {
              setIsDeleteModalOpen(false);
              setSelectedFileId(null);
            }
          }}
          buttonState={{ confirm: { disable: deleteFilePending } }}
        />
      </Dialog>

      <Dialog
        open={isDeleteDirectoryModalOpen}
        onOpenChange={(open) => {
          if (!deleteDirectoryPending) setIsDeleteDirectoryModalOpen(open);
        }}
      >
        <ConfirmationModal
          data={{
            dialogTitle: t("STORAGE_DETAIL.DELETE_DIRECTORY"),
            dialogSubtitle: t("STORAGE_DETAIL.ARE_YOU_SURE_YOU_WANT_TO_2"),
          }}
          onConfirm={async () => {
            if (selectedDirectoryId) {
              await handleDeleteDirectory(selectedDirectoryId);
              setSelectedDirectoryId(null);
              setIsDeleteDirectoryModalOpen(false);
            }
          }}
          onCancel={() => {
            if (!deleteDirectoryPending) {
              setIsDeleteDirectoryModalOpen(false);
              setSelectedDirectoryId(null);
            }
          }}
          buttonState={{ confirm: { disable: deleteDirectoryPending } }}
        />
      </Dialog>

      {/* File Preview Modal */}
      {selectedFile && (
        <FilePreviewModal
          open={isPreviewModalOpen}
          onOpenChange={setIsPreviewModalOpen}
          fileUrl={filePreviewUrl}
          fileName={selectedFile.name}
          fileExtension={selectedFile.extension}
          isLoading={isLoadingPreview}
        />
      )}
    </main>
  );
}
