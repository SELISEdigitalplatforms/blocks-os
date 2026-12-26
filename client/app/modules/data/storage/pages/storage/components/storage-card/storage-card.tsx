"use client";

import { Card, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { cn } from "@/lib/utils";
import { StorageProviderLabel } from "@/modules/data/storage/components/storage-provider-label/storage-provider-label";
import { Info, MoreVertical, Pencil } from "lucide-react";
import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useCan } from "@/lib/feature-access/feature-access-context";

// TODO: Uncomment when status feature is implemented
// export type StorageCardStatus = "Connected" | "Configured";

export interface StorageCardData {
  id: string;
  /** The stored `storageStrategy`; the card shows its label from the storage-provider helper. */
  provider: string;
  // status: StorageCardStatus; // TODO: Uncomment when status feature is implemented
  /** The configuration name, or the provider label when the name is empty. */
  title: string;
  // folderCount: number; // TODO: Uncomment when folder/file count feature is implemented
  // fileCount: number; // TODO: Uncomment when folder/file count feature is implemented
}

type StorageCardProps = {
  data: StorageCardData;
  onClick?: (id: string) => void;
  onViewDetails?: (id: string) => void;
  /** Edit the configuration's upload and verification settings. */
  onEdit?: (id: string) => void;
  onRemove?: (id: string) => void;
  onDisconnect?: (id: string) => void;
  /** The card's Export checkbox, when it can be exported. */
  select?: ReactNode;
};

export const StorageCard = ({
  data,
  onClick,
  onViewDetails,
  onEdit,
  select,
  // onRemove,
  // _onDisconnect, // TODO: Uncomment when status feature is implemented
}: StorageCardProps) => {
  const { t } = useT("data.storage");
  // Editing a storage configuration needs `storage::edit` (SPEC37 H13).
  const canEdit = useCan()("storage", "edit");
  const handleClick = (e: React.MouseEvent) => {
    e.preventDefault();
    e.stopPropagation();
    if (onClick) {
      onClick(data.id);
    }
  };

  const handleViewDetails = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (onViewDetails) {
      onViewDetails(data.id);
    }
  };

  const handleEdit = (e: React.MouseEvent) => {
    e.stopPropagation();
    onEdit?.(data.id);
  };

  // const handleRemoveOrDisconnect = (e: React.MouseEvent) => {
  //   e.stopPropagation();
  //   TODO: Uncomment when status feature is implemented
  //   if (data.status === "Configured" && onRemove) {
  //     onRemove(data.id);
  //   } else if (data.status === "Connected" && onDisconnect) {
  //     onDisconnect(data.id);
  //   }
  //   if (onRemove) {
  //     onRemove(data.id);
  //   }
  // };

  // TODO: Uncomment when status feature is implemented
  // const statusVariant = data.status === "Connected" ? "success" : "secondary";

  return (
    <Card
      onClick={handleClick}
      className={cn(
        "cursor-pointer shadow-none transition-shadow duration-200 hover:shadow-md",
        "relative flex h-full flex-col",
      )}
    >
      <CardHeader className="flex-row items-start justify-between gap-3 space-y-0">
        {select && <div className="pt-0.5">{select}</div>}
        <div className="min-w-0 flex-1">
          {/* TODO: Uncomment when status feature is implemented */}
          {/* <div className="mb-2">
            <Badge variant={statusVariant} className="h-5 w-fit text-xs font-medium">
              {data.status}
            </Badge>
          </div> */}
          <CardTitle
            className="line-clamp-2 break-words text-base font-semibold leading-tight"
            title={data.title}
          >
            {data.title}
          </CardTitle>
          <StorageProviderLabel
            value={data.provider}
            className="mt-1 gap-1.5 text-sm text-muted-foreground"
          />
        </div>
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <button
              onClick={(e) => {
                e.stopPropagation();
              }}
              className="shrink-0 text-muted-foreground hover:text-foreground"
            >
              <MoreVertical className="h-5 w-5" />
            </button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" onClick={(e) => e.stopPropagation()}>
            <DropdownMenuItem onClick={handleViewDetails} className="cursor-pointer">
              <Info className="mr-2 h-4 w-4" />
              {t("STORAGE_CARD.VIEW_DETAILS")}
            </DropdownMenuItem>
            {onEdit && canEdit && (
              <DropdownMenuItem onClick={handleEdit} className="cursor-pointer">
                <Pencil className="mr-2 h-4 w-4" />
                {t("common:EDIT")}
              </DropdownMenuItem>
            )}
            {/* <DropdownMenuItem
              onClick={handleRemoveOrDisconnect}
              className="cursor-pointer text-destructive focus:bg-destructive/10 focus:text-destructive"
            >
              TODO: Uncomment when status feature is implemented
              {data.status === "Configured" ? (
                <>
                  <Trash className="mr-2 h-4 w-4" />
                  Remove
                </>
              ) : (
                <>
                  <Unplug className="mr-2 h-4 w-4" />
                  Disconnect
                </>
              )}
              <Trash className="mr-2 h-4 w-4" />
              Remove
            </DropdownMenuItem> */}
          </DropdownMenuContent>
        </DropdownMenu>
      </CardHeader>
      {/* TODO: Uncomment when folder/file count feature is implemented */}
      {/* <CardContent className="flex flex-col gap-2 pt-0">
        <div className="flex items-center gap-3 text-xs text-low-emphasis">
          <div className="flex items-center gap-1">
            <Folder className="h-3.5 w-3.5" />
            <span>{data.folderCount} folders</span>
          </div>
          <div className="flex items-center gap-1">
            <File className="h-3.5 w-3.5" />
            <span>{data.fileCount} files</span>
          </div>
        </div>
      </CardContent> */}
    </Card>
  );
};
