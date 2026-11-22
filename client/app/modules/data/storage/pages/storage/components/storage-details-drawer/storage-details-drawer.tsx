"use client";

import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  Sheet,
  SheetContent,
  SheetHeader,
  SheetTitle,
} from "@/components/ui-kits/sheet/sheet";
import { cn } from "@/lib/utils";
import { formatDateTime } from "@/modules/data/lib/date-time";
import {
  IStorageConfiguration,
  StorageStrategyType,
} from "@/modules/data/storage/models/storage.model";
import { PackageOpen, Pencil, X } from "lucide-react";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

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

const providerColors: Record<StorageStrategyType, string> = {
  Amazon:
    "bg-orange-100 text-orange-600 dark:bg-orange-900/20 dark:text-orange-400",
  Azure: "bg-blue-100 text-blue-600 dark:bg-blue-900/20 dark:text-blue-400",
  SftpStorage:
    "bg-green-100 text-green-600 dark:bg-green-900/20 dark:text-green-400",
  S3Compatible:
    "bg-purple-100 text-purple-600 dark:bg-purple-900/20 dark:text-purple-400",
  AWS: "bg-orange-100 text-orange-600 dark:bg-orange-900/20 dark:text-orange-400",
};

const getProviderLabel = (provider: StorageStrategyType): string => {
  switch (provider) {
    case "Amazon":
      return "AWS";
    case "Azure":
      return "Azure";
    case "SftpStorage":
      return "SFTP";
    case "S3Compatible":
      return tStatic("data.storage", "STORAGE_DETAILS_DRAWER.AWS_S3_COMPATIBLE");
    default:
      return provider;
  }
};

export function StorageDetailsDrawer({
  open,
  onOpenChange,
  storage,
  onEdit,
}: StorageDetailsDrawerProps) {
  const { t } = useT("data.storage");
  if (!storage) return null;

  const providerLabel = getProviderLabel(storage.storageStrategy);
  const providerColorClass = providerColors[storage.storageStrategy];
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
                    <div className="flex items-center gap-2">
                      <div
                        className={cn(
                          "flex h-8 w-8 items-center justify-center rounded",
                          providerColorClass,
                        )}
                      >
                        {(storage.storageStrategy === "Amazon" ||
                          storage.storageStrategy === "AWS") && (
                          <img
                            src="/assets/images/amazon.png"
                            alt="AWS"
                            width={16}
                            height={16}
                            className="h-4 w-4 object-contain"
                          />
                        )}
                        {storage.storageStrategy === "Azure" && (
                          <img
                            src="/assets/images/azure.png"
                            alt={t("STORAGE_DETAILS_DRAWER.AZURE")}
                            width={16}
                            height={16}
                            className="h-4 w-4 object-contain"
                          />
                        )}
                        {storage.storageStrategy === "SftpStorage" && (
                          <PackageOpen className="h-4 w-4" />
                        )}
                        {storage.storageStrategy === "S3Compatible" && (
                          <img
                            src="/assets/images/amazon.png"
                            alt={t("STORAGE_DETAILS_DRAWER.AWS_S3_COMPATIBLE")}
                            width={16}
                            height={16}
                            className="h-4 w-4 object-contain"
                          />
                        )}
                      </div>
                      <span className="text-sm font-medium">
                        {providerLabel}
                      </span>
                    </div>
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
