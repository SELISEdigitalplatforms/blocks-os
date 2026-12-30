import { FilterChangeHandler } from "@/components/filter-toolbar";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { SaveStorageConfiguration } from "@/cross-modules/storage/pages/storage-configuration/save-storage-configuration/save-storage-configuration";
import type { IStorageConfiguration as ISavableStorageConfiguration } from "@/cross-modules/storage/models/storage.model";
import { useStoragePath } from "@/modules/data/hooks/use-scoped-path";
import { useGetStorageConfigurations } from "@/modules/data/storage/hooks/use-storage-configuration";
import { IStorageConfiguration } from "@/modules/data/storage/models/storage.model";
import { useMemo, useState } from "react";
import { useLocation, useNavigate } from "react-router";
import {
  filterStorageConfigurations,
  type StorageFilterValues,
} from "@/modules/data/storage/utils/filter-storage-configurations";
import { DownloadPanel } from "@/modules/data/storage/components/download-panel/download-panel";
import { StorageDetail } from "@/modules/data/storage/pages/storage-detail/storage-detail";
import {
  StorageCard,
  StorageCardData,
} from "@/modules/data/storage/pages/storage/components/storage-card/storage-card";
import { StorageDetailsDrawer } from "@/modules/data/storage/pages/storage/components/storage-details-drawer/storage-details-drawer";
import { StorageFiltersToolbar } from "@/modules/data/storage/pages/storage/components/storage-filters-toolbar/storage-filters-toolbar";
import { StorageConfigTransferActions } from "@/modules/data/storage/components/storage-config-transfer/storage-config-transfer-actions";
import { getStorageDisplayName } from "@/modules/data/storage/utils/storage-provider";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { TransferSelectAll, TransferSelectRow } from "@/components/data-transfer";

const DATA_STORAGE_MODULE = "data.storage";

type FilterValues = StorageFilterValues;

const mapConfigurationToCardData = (config: IStorageConfiguration): StorageCardData => ({
  id: config.itemId,
  provider: config.storageStrategy,
  title: getStorageDisplayName(config),
});

/**
 * The list and the save dialog read the same Storage Gets response; the dialog only knows the
 * provider as "AWS", which older configurations report as "Amazon".
 */
const toSavableConfiguration = (config: IStorageConfiguration): ISavableStorageConfiguration =>
  ({
    ...config,
    storageStrategy: config.storageStrategy === "Amazon" ? "AWS" : config.storageStrategy,
  }) as ISavableStorageConfiguration;

export function StorageContentsWrapper() {
  // Use useLocation to react to URL changes
  const location = useLocation();
  const params = new URLSearchParams(location.search);
  const storageId = params.get("id");

  // Render detail view or list view based on storageId query parameter.
  // The download panel is mounted here so it shows on both and survives navigation between them.
  return (
    <>
      {storageId ? <StorageDetail /> : <StorageContents />}
      <DownloadPanel />
    </>
  );
}

export function StorageContents() {
  const { t } = useT(DATA_STORAGE_MODULE);
  const navigate = useNavigate();
  const storagePath = useStoragePath();
  // Add (no configuration) and Edit (one configuration) share the dialog, as on the OS storage page.
  const [saveDialogOpen, setSaveDialogOpen] = useState<boolean>(false);
  const [editingStorage, setEditingStorage] = useState<IStorageConfiguration | null>(null);
  const [detailsOpen, setDetailsOpen] = useState<boolean>(false);
  const [selectedStorage, setSelectedStorage] = useState<IStorageConfiguration | null>(null);
  const [filters, setFilters] = useState<FilterValues>({
    search: "",
    providers: [],
    types: [],
  });

  const { data, isLoading, isFetching } = useGetStorageConfigurations();

  const loading = isLoading || isFetching;

  const handleCardClick = (id: string) => {
    navigate(`${storagePath}?id=${encodeURIComponent(id)}`);
  };

  const handleRemove = (id: string) => {
    console.error("Remove configuration:", id);
  };

  const configurations = useMemo(() => {
    if (!Array.isArray(data)) return [];
    const index = data.findIndex((item) => item.name === "Default");
    if (index > -1) {
      const temps = [...data];
      const [item] = temps.splice(index, 1);
      temps.unshift(item);
      return temps;
    }
    return data;
  }, [data]);

  const onChange: FilterChangeHandler<FilterValues> = (key, value) => {
    setFilters((prev) => ({ ...prev, [key]: value }));
  };

  const onReset = () => {
    setFilters({ search: "", providers: [], types: [] });
  };

  const filteredData = useMemo(() => {
    const filteredConfigurations = filterStorageConfigurations(configurations, filters);

    return filteredConfigurations.map(mapConfigurationToCardData);
  }, [configurations, filters]);

  // The configurations ticked for Export; Default is built in and never exported, and one no longer listed drops out.
  const [ticked, setTicked] = useState<ReadonlySet<string>>(() => new Set());
  const exportableIds = useMemo(
    () => new Set(configurations.filter((c) => c.name?.trim() !== "Default").map((c) => c.itemId)),
    [configurations],
  );
  const exportIds = [...ticked].filter((id) => exportableIds.has(id));
  const selectedIds = new Set(exportIds);
  const shownExportableIds = filteredData
    .map((storage) => storage.id)
    .filter((id) => exportableIds.has(id));

  const handleAddConfiguration = () => {
    setEditingStorage(null);
    setSaveDialogOpen(true);
  };

  const handleEdit = (id: string) => {
    const storage = configurations.find((config) => config.itemId === id);
    if (storage) {
      setEditingStorage(storage);
      setSaveDialogOpen(true);
    }
  };

  const handleViewDetails = (id: string) => {
    const storage = configurations.find((config) => config.itemId === id);
    if (storage) {
      setSelectedStorage(storage);
      setDetailsOpen(true);
    }
  };

  return (
    <div className="flex flex-col">
      <div className="mt-2 rounded-sm border bg-card p-6">
        <StorageFiltersToolbar
          filters={filters}
          onChange={onChange}
          onReset={onReset}
          onAddConfiguration={handleAddConfiguration}
          onConnectStorage={() => console.error("Connect to storage")}
          actions={
            <>
              {!loading && shownExportableIds.length > 0 && (
                <TransferSelectAll
                  shownIds={shownExportableIds}
                  selectedIds={selectedIds}
                  onChange={setTicked}
                />
              )}
              <StorageConfigTransferActions
                canExport={!loading && configurations.some((c) => c.name !== "Default")}
                selectedIds={exportIds}
                onExported={() => setTicked(new Set())}
              />
            </>
          }
        />

        {loading && (
          <div className="grid grid-cols-1 gap-6 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4">
            {[...Array(4)].map((_, index) => (
              <div
                key={index}
                className="flex h-full flex-col rounded-sm border bg-card p-5 shadow-xs"
              >
                <div className="flex items-start gap-3 pb-3">
                  <Skeleton className="h-10 w-10 rounded-md" />
                  <div className="flex-1 space-y-2">
                    <Skeleton className="h-5 w-20" />
                    <Skeleton className="h-5 w-full" />
                  </div>
                  <Skeleton className="h-5 w-5" />
                </div>
              </div>
            ))}
          </div>
        )}
        {!loading && filteredData.length > 0 && (
          <div className="grid grid-cols-1 gap-6 md:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4">
            {filteredData.map((storage) => (
              <StorageCard
                key={storage.id}
                data={storage}
                onClick={handleCardClick}
                onViewDetails={handleViewDetails}
                onEdit={handleEdit}
                onRemove={handleRemove}
                select={
                  exportableIds.has(storage.id) && (
                    <TransferSelectRow
                      id={storage.id}
                      name={storage.title}
                      selectedIds={selectedIds}
                      onChange={setTicked}
                    />
                  )
                }
                // onDisconnect={handleDisconnect}
              />
            ))}
          </div>
        )}
        {!loading && filteredData.length === 0 && (
          <div className="flex h-64 items-center justify-center">
            <p className="text-muted-foreground">
              {t("STORAGE_CONTENTS.NO_STORAGE_CONFIGURATIONS_FOUND")}
            </p>
          </div>
        )}
      </div>

      <Dialog
        open={saveDialogOpen}
        onOpenChange={(nextOpen) => {
          setSaveDialogOpen(nextOpen);
          if (!nextOpen) setEditingStorage(null);
        }}
      >
        <SaveStorageConfiguration
          configuration={editingStorage ? toSavableConfiguration(editingStorage) : undefined}
          onClose={setSaveDialogOpen}
        />
      </Dialog>

      <StorageDetailsDrawer
        open={detailsOpen}
        onOpenChange={setDetailsOpen}
        storage={selectedStorage}
        // Close the drawer first: the dialog and the drawer are both modal.
        onEdit={(storage) => {
          setDetailsOpen(false);
          handleEdit(storage.itemId);
        }}
      />
    </div>
  );
}
