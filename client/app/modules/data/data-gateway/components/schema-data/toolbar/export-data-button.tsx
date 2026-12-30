"use client";

import { useRef } from "react";
import { Download } from "lucide-react";
import { v4 as uuidv4 } from "uuid";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { toast } from "@/hooks/use-toast";
import { useSchemaDataExport } from "@/modules/data/data-gateway/hooks/use-configuration";
import {
  currentTokenProject,
  projectNameOf,
  showSchemaDataExportFailedToast,
  useSchemaDataExportStore,
} from "@/components/schema-data-export";

interface ExportDataButtonProps {
  schemaName: string;
  /** True while the Data tab has no records to export: loading, an error, or 0 records (C1). */
  disabled: boolean;
}

/**
 * Starts the export of every record of the schema (#346). The file downloads later through the app-level
 * `SchemaDataExportListener`, which reads the pending entry added here.
 */
export function ExportDataButton({ schemaName, disabled }: Readonly<ExportDataButtonProps>) {
  const { t } = useT("data.gateway.schema");
  const { mutateAsync: exportSchemaData, isPending } = useSchemaDataExport();
  // Guards a second click before the pending state re-renders the button (C2).
  const inFlightRef = useRef(false);

  const handleExport = async () => {
    if (inFlightRef.current) return;
    // The file can only be fetched in the token's project, so the entry records it now (D12).
    const projectKey = currentTokenProject();
    if (!projectKey) {
      showSchemaDataExportFailedToast();
      return;
    }
    inFlightRef.current = true;
    try {
      // Only the schema and a correlation id: no filter, sort, projection or project key (H2).
      const response = await exportSchemaData({ schemaName, messageCoRelationId: uuidv4() });
      const fileId = response?.isSuccess ? response.data?.itemId : undefined;
      if (!fileId) {
        showSchemaDataExportFailedToast();
        return;
      }
      useSchemaDataExportStore.getState().add({
        fileId,
        projectKey,
        projectName: projectNameOf(projectKey),
        schemaName,
      });
      toast({
        title: t("SCHEMA_DATA_EXPORT.EXPORT_IN_PROGRESS"),
        description: t("SCHEMA_DATA_EXPORT.DOWNLOAD_BEGINS_AUTOMATICALLY"),
        variant: "info",
      });
    } catch {
      showSchemaDataExportFailedToast();
    } finally {
      inFlightRef.current = false;
    }
  };

  const label = t("SCHEMA_DATA_EXPORT.EXPORT_DATA");
  return (
    <Button
      // The Data tab renders inside the schema structure <form>; a default (submit) button would
      // also submit that form and open its "Save changes?" dialog.
      type="button"
      size="icon"
      variant="ghost"
      className="h-8 w-8"
      onClick={() => void handleExport()}
      disabled={disabled || isPending}
      title={label}
      aria-label={label}
    >
      <Download className="h-4 w-4" />
    </Button>
  );
}
