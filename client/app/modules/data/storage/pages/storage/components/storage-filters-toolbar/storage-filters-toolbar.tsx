import type { ReactNode } from "react";
import React from "react";
import { FilterChangeHandler, FilterToolbar } from "@/components/filter-toolbar";
import { Plus, ChevronDown } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { useT } from "@seliseblocks/genesis-os/i18n";
import {
  STORAGE_PROVIDER_FILTER_KEYS,
  getStorageProviderLabel,
} from "@/modules/data/storage/utils/storage-provider";
import { useCan } from "@/lib/feature-access/feature-access-context";

type FilterValues = {
  search: string;
  providers: string[];
  types: string[];
};

type StorageFiltersToolbarProps = {
  filters: FilterValues;
  onChange: FilterChangeHandler<FilterValues>;
  onReset: () => void;
  onAddConfiguration: () => void;
  onConnectStorage: () => void;
  /** Shown before the Add menu (Import and Export). */
  actions?: ReactNode;
};

export function StorageFiltersToolbar({
  filters,
  onChange,
  onReset,
  onAddConfiguration,
  actions,
  // onConnectStorage,
}: StorageFiltersToolbarProps) {
  const { t } = useT("data.storage");
  // Adding a storage configuration needs `storage::edit` (SPEC37 H13).
  const canEdit = useCan()("storage", "edit");
  return (
    <div className="mb-6 flex items-center justify-between gap-3">
      <div className="flex-1">
        <FilterToolbar
          filters={[
            { key: "search", type: "SearchInput", label: t("common:SEARCH") },
            {
              key: "providers",
              type: "MultiSelect",
              label: t("STORAGE_FILTERS_TOOLBAR.PROVIDER"),
              props: {
                options: STORAGE_PROVIDER_FILTER_KEYS.map((key) => ({
                  label: getStorageProviderLabel(key),
                  value: key,
                })),
              },
            },
            // TODO: Implement Type filter later
            // {
            //   key: "types",
            //   type: "MultiSelect",
            //   label: "Type",
            //   props: {
            //     options: [
            //       { label: "Connected", value: "Connected" },
            //       { label: "Configured", value: "Configured" },
            //     ],
            //   },
            // },
          ]}
          values={filters}
          defaultValues={{ search: "", providers: [], types: [] }}
          onChange={onChange}
          onReset={onReset}
        />
      </div>
      <div className="flex items-center gap-2">
        {actions}
        {canEdit && (
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="outline" size="sm" className="gap-2">
                {t("common:ADD")}
                <ChevronDown className="h-4 w-4" />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              <DropdownMenuItem onClick={onAddConfiguration}>
                <Plus className="mr-2 h-4 w-4" />
                {t("STORAGE_FILTERS_TOOLBAR.ADD_CONFIGURATION")}
              </DropdownMenuItem>
              {/* <DropdownMenuItem onClick={onConnectStorage}>
            <Plus className="mr-2 h-4 w-4" />
            Connect to your storage
          </DropdownMenuItem> */}
            </DropdownMenuContent>
          </DropdownMenu>
        )}
      </div>
    </div>
  );
}
