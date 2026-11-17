"use client";

import Stepperwithoutindicator from "@/modules/data/components/stepper/stepper-without-indicator";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Label } from "@/components/ui-kits/label/label";
import {
  RadioGroup,
  RadioGroupItem,
} from "@/components/ui-kits/radio-group/radio-group";
import { toast, showErrorToast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useNotificationListener } from "@/modules/data/hooks/use-notification-listener";
import { ISchemaExportNotificationData } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import type { IGetFileByFileIDResponse } from "@/modules/data/storage/models/storage.model";
import { storageService } from "@/modules/data/storage/services/storage.service";
import { useQueryClient } from "@tanstack/react-query";
import { DialogTrigger } from "@radix-ui/react-dialog";
import { Download } from "lucide-react";
import { useCallback, useRef, useState } from "react";
import { v4 as uuidv4 } from "uuid";
import { useSchemaExport } from "@/modules/data/data-gateway/hooks/use-configuration";
import {
  SchemaExportOption,
  SchemaExportOptionValue,
} from "@/modules/data/data-gateway/models/data-service";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

const exportFormats = [{ id: "json", label: "JSON" }] as const;

type ExportFormatId = (typeof exportFormats)[number]["id"];

const OPTIONAL_KEYS = ["accessPolicies", "validationRules"] as const;
type OptionalExportKey = (typeof OPTIONAL_KEYS)[number];

interface ExportOptionRow {
  key: "schema" | OptionalExportKey;
  label: string;
  description: string;
  alwaysSelected: boolean;
}

const EXPORT_OPTIONS: ExportOptionRow[] = [
  {
    key: "schema",
    get label() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.SCHEMA"); },
    get description() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.STRUCTURE_AND_FIELD_ACCESS_LEVELS_READ"); },
    alwaysSelected: true,
  },
  {
    key: "accessPolicies",
    get label() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.ACCESS_POLICIES"); },
    get description() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.RLS_AND_CLS_POLICIES_FROM_DATA"); },
    alwaysSelected: false,
  },
  {
    key: "validationRules",
    get label() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.VALIDATION_RULES"); },
    get description() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "EXPORT_SCHEMA_MODAL.PER_FIELD_VALIDATION_RULES"); },
    alwaysSelected: false,
  },
];

function calculateExportOption(
  selectedKeys: Set<string>,
): SchemaExportOptionValue {
  const hasAccessPolicies = selectedKeys.has("accessPolicies");
  const hasValidationRules = selectedKeys.has("validationRules");
  if (hasAccessPolicies && hasValidationRules) {
    return SchemaExportOption.All;
  }
  if (hasAccessPolicies) {
    return SchemaExportOption.AccessPolicies;
  }
  if (hasValidationRules) {
    return SchemaExportOption.ValidationRules;
  }
  return SchemaExportOption.Schema;
}

function areAllOptionalSelected(selectedKeys: Set<string>): boolean {
  return OPTIONAL_KEYS.every((k) => selectedKeys.has(k));
}

function areSomeOptionalSelected(selectedKeys: Set<string>): boolean {
  return OPTIONAL_KEYS.some((k) => selectedKeys.has(k));
}

/** Matches UILM-style payloads: `{ Message: { FileId } }` or a flat `{ FileId }`. */
function extractExportFileIdFromNotification(
  notificationData: ISchemaExportNotificationData,
): string | undefined {
  try {
    const raw = notificationData.message.denormalizedPayload;
    const parsed = typeof raw === "string" ? JSON.parse(raw) : raw;
    const message = parsed?.Message ?? parsed;
    if (
      message &&
      typeof message === "object" &&
      "IsSuccess" in message &&
      (message as { IsSuccess?: boolean }).IsSuccess === false
    ) {
      return undefined;
    }
    const fileId =
      message?.FileId ?? message?.fileId ?? parsed?.FileId ?? parsed?.fileId;
    return typeof fileId === "string" && fileId.length > 0 ? fileId : undefined;
  } catch {
    return undefined;
  }
}

export default function ExportSchemaModal({
  onClose,
}: {
  onClose: () => void;
}) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [currentStep, setCurrentStep] = useState(1);
  const projectKey = useProjectStore().selectedProject?.tenantId || "";

  const [selectedKeys, setSelectedKeys] = useState<Set<string>>(
    new Set(["schema"]),
  );
  const [selectedFormat, setSelectedFormat] = useState<ExportFormatId>(
    exportFormats[0].id,
  );
  const [downloadChecked, setDownloadChecked] = useState(true);

  const queryClient = useQueryClient();
  const { mutateAsync: exportSchemaAsync, isPending: isExporting } =
    useSchemaExport();
  const downloadedRef = useRef(false);
  /** File IDs from the latest export request(s) we are still trying to download (superseded exports are removed). */
  const pendingExportFileIdsRef = useRef<Set<string>>(new Set());

  const handleNotificationData = useCallback(
    async (notificationData: ISchemaExportNotificationData) => {
      if (!projectKey) return;

      const fileId = extractExportFileIdFromNotification(notificationData);
      if (!fileId || !pendingExportFileIdsRef.current.has(fileId)) return;

      try {
        const file = await queryClient.fetchQuery<IGetFileByFileIDResponse>({
          queryKey: ["getFilesDownload", fileId, projectKey],
          queryFn: () =>
            storageService.file.getFilesDownloadUrl({ fileId, projectKey }),
          staleTime: 0,
        });

        if (!pendingExportFileIdsRef.current.has(fileId)) return;

        pendingExportFileIdsRef.current.delete(fileId);

        if (file.isSuccess && file.url && !downloadedRef.current) {
          downloadedRef.current = true;
          const a = document.createElement("a");
          a.href = file.url;
          a.download = file.name?.trim() ?? "";
          document.body.appendChild(a);
          a.click();
          document.body.removeChild(a);
          toast({
            title: t("common:STATUS"),
            description: t("EXPORT_SCHEMA_MODAL.SCHEMA_EXPORT_DOWNLOADED_SUCCESSFULLY"),
            variant: "success",
          });
        }
      } catch {
        pendingExportFileIdsRef.current.delete(fileId);
        toast({
          title: t("EXPORT_SCHEMA_MODAL.DOWNLOAD_FAILED"),
          description:
            t("EXPORT_SCHEMA_MODAL.DOWNLOAD_FAILED_PLEASE_CHECK_THE_LOGS"),
          variant: "destructive",
        });
      }
    },
    [projectKey, queryClient, t],
  );

  /** Backend notifier payload for schema export completion. */
  useNotificationListener("schema-export", handleNotificationData);

  const toggleOptionalExport = useCallback(
    (key: OptionalExportKey, checked: boolean) => {
      setSelectedKeys((prev) => {
        const next = new Set(prev);
        next.add("schema");
        if (checked) {
          next.add(key);
        } else {
          next.delete(key);
        }
        return next;
      });
    },
    [],
  );

  const handleSelectAllChange = useCallback((checked: boolean) => {
    setSelectedKeys((prev) => {
      const next = new Set(prev);
      if (checked) {
        next.add("schema");
        for (const k of OPTIONAL_KEYS) {
          next.add(k);
        }
      } else {
        for (const k of OPTIONAL_KEYS) {
          next.delete(k);
        }
      }
      return next;
    });
  }, []);

  const handleSelectFileType = () => {
    setCurrentStep(2);
  };

  const handleBack = () => {
    setCurrentStep(1);
  };

  const handleExport = async () => {
    try {
      const exportOption = calculateExportOption(selectedKeys);

      const exportResponse = await exportSchemaAsync({
        projectKey,
        messageCoRelationId: uuidv4(),
        exportOption,
      });

      if (!exportResponse.isSuccess) {
        throw new Error(exportResponse.message || t("EXPORT_SCHEMA_MODAL.EXPORT_REQUEST_FAILED"));
      }

      const itemId = exportResponse.data?.itemId;
      if (!itemId) {
        throw new Error(t("EXPORT_SCHEMA_MODAL.EXPORT_SUCCEEDED_BUT_NO_FILE_ID"));
      }

      toast({
        title: t("EXPORT_SCHEMA_MODAL.EXPORT_IN_PROGRESS"),
        description: t("EXPORT_SCHEMA_MODAL.DOWNLOAD_BEGINS_AUTOMATICALLY_WHEN"),
        variant: "info",
      });

      downloadedRef.current = false;
      pendingExportFileIdsRef.current.clear();
      pendingExportFileIdsRef.current.add(itemId);

      setCurrentStep(1);
      setSelectedKeys(new Set(["schema"]));
      setDownloadChecked(false);
      onClose();
    } catch (error) {
      showErrorToast({
        errors: [
          error instanceof Error
            ? error.message
            : t("EXPORT_SCHEMA_MODAL.EXPORT_FAILED_PLEASE_TRY_AGAIN"),
        ],
      });
    }
  };

  const selectAllChecked = areAllOptionalSelected(selectedKeys);
  const selectAllIndeterminate =
    !selectAllChecked && areSomeOptionalSelected(selectedKeys);

  return (
    <DialogContent className="flex max-h-[85vh] flex-col overflow-hidden rounded-sm border border-border/40 sm:max-w-[420px]">
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 text-sm font-semibold text-foreground">
          <Download className="h-4 w-4 text-indigo-400" />
          {t("EXPORT_SCHEMA_MODAL.EXPORT_SCHEMA")}
        </DialogTitle>
        <DialogDescription className="text-xs text-muted-foreground/60">
          {t("EXPORT_SCHEMA_MODAL.SELECT_THE_DATA_YOU_D_LIKE")}
        </DialogDescription>
      </DialogHeader>

      <div className="flex-1 overflow-y-auto">
        <Stepperwithoutindicator currentStep={currentStep} stepNumber={1}>
          <div className="space-y-3 py-1">
            {/* Select all row */}
            <div className="flex items-center gap-3 border-b border-border/30 pb-3">
              <Checkbox
                id="export-schema-select-all"
                checked={
                  selectAllIndeterminate ? "indeterminate" : selectAllChecked
                }
                onCheckedChange={(checked) => handleSelectAllChange(checked === true)}
              />
              <Label htmlFor="export-schema-select-all" className="cursor-pointer text-sm font-medium text-foreground/80">
                {t("EXPORT_SCHEMA_MODAL.SELECT_ALL")}
              </Label>
            </div>

            {/* Options */}
            <div className="flex flex-col gap-3">
              {EXPORT_OPTIONS.map((opt) => (
                <label
                  key={opt.key}
                  htmlFor={`export-opt-${opt.key}`}
                  className={`flex cursor-pointer items-start gap-3 rounded-sm border p-3 transition-colors ${
                    selectedKeys.has(opt.key)
                      ? "border-primary/30 bg-primary/5"
                      : "border-border/30 bg-muted/5 hover:bg-muted/10"
                  }`}
                >
                  <Checkbox
                    id={`export-opt-${opt.key}`}
                    checked={selectedKeys.has(opt.key)}
                    disabled={opt.alwaysSelected}
                    onCheckedChange={(checked) => {
                      if (opt.key === "schema") return;
                      toggleOptionalExport(opt.key, checked === true);
                    }}
                    className="mt-0.5 shrink-0"
                  />
                  <div className="flex flex-col gap-0.5">
                    <span className={`text-sm font-medium ${opt.alwaysSelected ? "text-muted-foreground/60" : "text-foreground/80"}`}>
                      {opt.label}
                    </span>
                    <span className="text-xs text-muted-foreground/50">{opt.description}</span>
                  </div>
                </label>
              ))}
            </div>
          </div>
        </Stepperwithoutindicator>

        <Stepperwithoutindicator currentStep={currentStep} stepNumber={2}>
          <div className="space-y-4 py-1 pr-2">
            <RadioGroup value={selectedFormat} onValueChange={(val) => setSelectedFormat(val as ExportFormatId)} className="space-y-2">
              {exportFormats.map((fmt) => (
                <div key={fmt.id} className="flex items-center gap-2">
                  <RadioGroupItem value={fmt.id} id={`fmt-${fmt.id}`} />
                  <Label htmlFor={`fmt-${fmt.id}`} className="text-sm text-foreground/80">{fmt.label}</Label>
                </div>
              ))}
            </RadioGroup>

            <p className="text-xs text-muted-foreground/50">{t("EXPORT_SCHEMA_MODAL.HOW_WOULD_YOU_LIKE_TO_EXPORT")}</p>

            <div className="flex items-center gap-2">
              <Checkbox id="schema-download" checked={downloadChecked} onCheckedChange={(checked) => setDownloadChecked(checked === true)} />
              <Label htmlFor="schema-download" className="cursor-pointer text-sm text-foreground/80">{t("common:DOWNLOAD")}</Label>
            </div>
          </div>
        </Stepperwithoutindicator>
      </div>

      <div className="mt-auto border-t border-border/40 pt-4">
        {currentStep === 1 ? (
          <div className="flex flex-row-reverse gap-2">
            <Button size="sm" className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]" onClick={handleSelectFileType}>
              {t("EXPORT_SCHEMA_MODAL.SELECT_FILE_TYPE")}
            </Button>
            <DialogTrigger asChild>
              <Button variant="ghost" size="sm" className="border border-border/40 text-muted-foreground/70">{t("common:CANCEL")}</Button>
            </DialogTrigger>
          </div>
        ) : (
          <div className="flex justify-between gap-2">
            <DialogTrigger asChild>
              <Button variant="ghost" size="sm" className="border border-border/40 text-muted-foreground/70">{t("common:CANCEL")}</Button>
            </DialogTrigger>
            <div className="flex gap-2">
              <Button size="sm" variant="ghost" className="border border-border/40" onClick={handleBack}>{t("common:BACK")}</Button>
              <Button size="sm" className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]" onClick={handleExport} disabled={!downloadChecked || isExporting}>
                {isExporting ? t("EXPORT_SCHEMA_MODAL.EXPORTING") : t("EXPORT_SCHEMA_MODAL.EXPORT")}
              </Button>
            </div>
          </div>
        )}
      </div>
    </DialogContent>
  );
}
