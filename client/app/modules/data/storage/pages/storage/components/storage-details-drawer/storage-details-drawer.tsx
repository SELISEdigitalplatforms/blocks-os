"use client";

import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  Sheet,
  SheetContent,
  SheetHeader,
  SheetTitle,
} from "@/components/ui-kits/sheet/sheet";
import { formatDateTime } from "@/modules/data/lib/date-time";
import { StorageProviderLabel } from "@/modules/data/storage/components/storage-provider-label/storage-provider-label";
import { IStorageConfiguration } from "@/modules/data/storage/models/storage.model";
import { Pencil, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface StorageDetailsDrawerProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  storage: IStorageConfiguration | null;
  /** Opens the Edit Storage Configuration dialog for this configuration; no Edit button without it. */
  onEdit?: (storage: IStorageConfiguration) => void;
}

/**
 * The settings the Edit Storage Configuration dialog changes. A configuration that predates them
 * omits them, and the backend then applies these defaults (600s / 300s / 5 MiB / none), as the
 * dialog does.
 */
const DEFAULT_UPLOAD_URL_EXPIRY_SECONDS = 600;
const DEFAULT_DOWNLOAD_URL_EXPIRY_SECONDS = 300;
const DEFAULT_MAX_FILE_SIZE_MB = 5;
const BYTES_PER_MB = 1024 * 1024;

const toMaxFileSizeMb = (bytes?: number): number =>
  bytes && bytes > 0 ? Math.round((bytes / BYTES_PER_MB) * 100) / 100 : DEFAULT_MAX_FILE_SIZE_MB;

const DetailRow = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <div>
    <div className="mb-1 text-xs text-muted-foreground">{label}</div>
    <div className="text-sm font-medium">{children}</div>
  </div>
);

export function StorageDetailsDrawer({
  open,
  onOpenChange,
  storage,
  onEdit,
}: StorageDetailsDrawerProps) {
  const { t } = useT("data.storage");
  if (!storage) return null;

  const verificationRequiredFor = storage.uploadCompletionRequiredFor ?? [];

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent side="right" className="w-full p-0 sm:max-w-md" hideClose>
        <div className="flex h-full flex-col">
          {/* Header */}
          <SheetHeader className="border-b border-border px-6 py-4">
            <div className="flex items-center justify-between">
              <SheetTitle className="text-lg font-semibold">{t("common:DETAILS")}</SheetTitle>
              <div className="flex items-center gap-3">
                {onEdit && (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="gap-2"
                    onClick={() => onEdit(storage)}
                  >
                    <Pencil className="h-4 w-4" />
                    {t("common:EDIT")}
                  </Button>
                )}
                <button
                  onClick={() => onOpenChange(false)}
                  className="rounded-sm opacity-70 ring-offset-background transition-opacity hover:opacity-100 focus:outline-hidden focus:ring-2 focus:ring-ring focus:ring-offset-2"
                >
                  <X className="h-4 w-4" />
                  <span className="sr-only">{t("common:CLOSE")}</span>
                </button>
              </div>
            </div>
          </SheetHeader>

          {/* Content */}
          <div className="flex-1 overflow-y-auto px-6 py-6">
            <div className="space-y-6">
              {/* Properties Section */}
              <div>
                <h3 className="mb-4 text-sm font-medium text-muted-foreground">
                  {t("STORAGE_DETAILS_DRAWER.PROPERTIES")}
                </h3>

                <div className="space-y-4">
                  {/* Name */}
                  <div>
                    <div className="mb-1 text-xs text-muted-foreground">
                      {t("common:NAME")}
                    </div>
                    <div className="text-sm font-medium">{storage.name}</div>
                  </div>

                  {/* Storage Provider */}
                  <div>
                    <div className="mb-2 text-xs text-muted-foreground">
                      {t("STORAGE_DETAILS_DRAWER.STORAGE_PROVIDER")}
                    </div>
                    <StorageProviderLabel
                      value={storage.storageStrategy}
                      size="md"
                      className="gap-2"
                      labelClassName="text-sm font-medium"
                    />
                  </div>

                  {/* Owner */}
                  <div>
                    <div className="mb-1 text-xs text-muted-foreground">
                      {t("STORAGE_DETAILS_DRAWER.OWNER")}
                    </div>
                    <div className="text-sm font-medium">
                      {storage.createdBy || t("STORAGE_DETAILS_DRAWER.ME")}
                    </div>
                  </div>

                  {/* Type */}
                  <div>
                    <div className="mb-2 text-xs text-muted-foreground">
                      {t("common:TYPE")}
                    </div>
                    <Badge
                      variant="secondary"
                      className="h-6 w-fit text-xs font-medium"
                    >
                      {t("STORAGE_DETAILS_DRAWER.CONFIGURED")}
                    </Badge>
                  </div>

                  {/* Last Modified */}
                  <div>
                    <div className="mb-1 text-xs text-muted-foreground">
                      {t("STORAGE_DETAILS_DRAWER.LAST_MODIFIED")}
                    </div>
                    <div className="text-sm font-medium">
                      {formatDateTime(storage.lastUpdatedDate)}
                    </div>
                  </div>

                  {/* Date Created */}
                  <div>
                    <div className="mb-1 text-xs text-muted-foreground">
                      {t("STORAGE_DETAILS_DRAWER.DATE_CREATED")}
                    </div>
                    <div className="text-sm font-medium">
                      {formatDateTime(storage.createdDate)}
                    </div>
                  </div>
                </div>
              </div>

              {/* The settings the Edit Storage Configuration dialog changes */}
              <div className="border-t border-border pt-6">
                <h3 className="mb-4 text-sm font-medium text-muted-foreground">
                  {t("STORAGE_DETAILS_DRAWER.UPLOAD_VERIFICATION_SETTINGS")}
                </h3>

                <div className="space-y-4">
                  <DetailRow label={t("STORAGE_DETAILS_DRAWER.UPLOAD_URL_EXPIRY_SECONDS")}>
                    {storage.uploadUrlExpirySeconds ?? DEFAULT_UPLOAD_URL_EXPIRY_SECONDS}
                  </DetailRow>
                  <DetailRow label={t("STORAGE_DETAILS_DRAWER.DOWNLOAD_URL_EXPIRY_SECONDS")}>
                    {storage.downloadUrlExpirySeconds ?? DEFAULT_DOWNLOAD_URL_EXPIRY_SECONDS}
                  </DetailRow>
                  <DetailRow label={t("STORAGE_DETAILS_DRAWER.MAXIMUM_FILE_SIZE_MB")}>
                    {toMaxFileSizeMb(storage.maxFileSizeInBytes)}
                  </DetailRow>
                  <DetailRow label={t("STORAGE_DETAILS_DRAWER.REQUIRE_UPLOAD_VERIFICATION_FOR")}>
                    {verificationRequiredFor.length > 0 ? (
                      <div className="flex flex-wrap gap-2">
                        {verificationRequiredFor.map((access) => (
                          <Badge
                            key={access}
                            variant="secondary"
                            className="h-6 w-fit text-xs font-medium"
                          >
                            {access}
                          </Badge>
                        ))}
                      </div>
                    ) : (
                      t("STORAGE_DETAILS_DRAWER.NOT_REQUIRED")
                    )}
                  </DetailRow>
                </div>
              </div>
            </div>
          </div>
        </div>
      </SheetContent>
    </Sheet>
  );
}
