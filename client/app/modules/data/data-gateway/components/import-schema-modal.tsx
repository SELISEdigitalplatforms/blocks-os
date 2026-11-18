import {
  FileInput,
  FileUploader,
  FileUploaderContent,
  FileUploaderItem,
} from "@/components/file-uploader/file-uploader";
import { Button } from "@/components/ui-kits/button/button";
import {
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { ModuleName } from "@/constants/modules.constants";
import { useImportSchemaFile } from "@/modules/data/data-gateway/hooks/use-configuration";
import { IImportFile } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import {
  useGetPreSignedUrlForUpload,
  useUploadFile,
} from "@/modules/data/storage/hooks/use-storage-file";
import { storageService } from "@/modules/data/storage/services/storage.service";
import { getRuntimeEnv } from "@/lib/runtime-env";
import {
  ArrowDownToLine,
  CloudUpload,
  Paperclip,
  TriangleAlert,
} from "lucide-react";
import { useState } from "react";
import { v4 as uuidv4 } from "uuid";
import { useT } from "@seliseblocks/genesis-os/i18n";

const FileSvgDraw = () => {
  const { t } = useT("data.gateway.schema");
  return (
    <>
      <div className="mb-3 h-8 w-8 text-border-medium-emphasis">
        <CloudUpload />
      </div>
      <div className="mb-1 text-sm text-high-emphasis">
        <span className="font-semibold text-primary">{t("IMPORT_SCHEMA_MODAL.CLICK_TO_UPLOAD")}</span>
        {t("IMPORT_SCHEMA_MODAL.OR_DRAG_AND_DROP")}
      </div>
      <div className="text-xs text-low-emphasis">
        {t("IMPORT_SCHEMA_MODAL.JSON_ONLY_MAXIMUM_FILE_5MB")}
      </div>
    </>
  );
};

interface IImportFilesModalProps {
  projectKey: string;
  onClose(): void;
}

export default function ImportSchemaModal({
  projectKey,
  onClose,
}: IImportFilesModalProps) {
  const { t } = useT("data.gateway.schema");
  const [files, setFiles] = useState<File[] | null>(null);

  const { mutateAsync: getPresignedUrl, isPending: isGettingPresignedUrl } =
    useGetPreSignedUrlForUpload();
  const { mutateAsync: uploadFileMutate, isPending: isUploadingFile } =
    useUploadFile();
  const { mutateAsync: uploadSchemaFile, isPending: isUploadingSchemaFile } =
    useImportSchemaFile({} as IImportFile);
  const [isUploadingBatch, setIsUploadingBatch] = useState(false);

  const isBusy =
    isGettingPresignedUrl ||
    isUploadingFile ||
    isUploadingSchemaFile ||
    isUploadingBatch;

  const downloadTemplate = async () => {
    try {
      const url = getRuntimeEnv("BLOCKS_DATA_IMPORT_SAMPLE_FILE");

      const filename = "SCHEMA_TEMPLATE.json";

      if (!url) throw new Error("No URL received");

      // Fetch as blob
      const response = await fetch(url);
      if (!response.ok) throw new Error("File fetch failed");
      const blob = await response.blob();

      // Create a temporary object URL
      const blobUrl = window.URL.createObjectURL(blob);

      // Trigger download
      const link = document.createElement("a");
      link.href = blobUrl;
      link.download = filename;
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);

      // Cleanup
      window.URL.revokeObjectURL(blobUrl);
    } catch (err) {
      console.error(err);
      showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.FAILED_TO_DOWNLOAD_TEMPLATE") });
    }
  };

  const dropZoneConfig = {
    maxFiles: 1,
    maxSize: 1024 * 1024 * 5, // 5MB as mentioned in the UI
    multiple: false,
    accept: {
      "application/json": [".json"],
    },
  };

  const uploadFile = async (file: File) => {
    try {
      const res = await getPresignedUrl({
        itemId: "",
        accessModifier: "Public",
        configurationName: "Default",
        name: file.name,
        projectKey,
        tags: "",
        metaData: "",
        parentDirectoryId: "",
        moduleName: ModuleName.DataGateway,
      });

      if (!res.isSuccess) {
        throw new Error("Failed to get pre-signed URL");
      }

      const fileId = res.fileId;
      await uploadFileMutate({
        url: res.uploadUrl,
        file,
        headers: res.requiredHeaders,
      });

      const uploadedFile = await storageService.file.getFileByFileId({
        itemId: fileId,
        projectKey,
      });

      const payload: IImportFile = {
        messageCoRelationId: uuidv4(),
        fileId,
        projectKey,
      };

      await uploadSchemaFile(payload);

      return {
        fileId: uploadedFile.itemId,
        url: uploadedFile.url,
        name: file.name,
      };
    } catch (error) {
      console.error("Error uploading file:", file.name, error);

      throw error;
    }
  };

  const handleUpload = async () => {
    if (!files || files.length === 0) {
      showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.PLEASE_SELECT_FILES_TO_UPLOAD") });
      return;
    }

    setIsUploadingBatch(true);

    try {
      const uploadPromises = files.map((file) => uploadFile(file));
      await Promise.all(uploadPromises);

      // reset & close
      setFiles(null);
      onClose(); // <-- close the modal

      showSuccessToast({ description: t("IMPORT_SCHEMA_MODAL.PROCESSING_SCHEMA_UPLOAD") });
    } catch (error) {
      if (isErrorWithErrors(error)) {
        showErrorToast({ errors: error.errors });
      } else {
        showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.SOMETHING_WENT_WRONG_DURING_UPLOAD") });
      }
    } finally {
      setIsUploadingBatch(false);
    }
  };


  return (
    <DialogContent className="rounded-sm border border-border/40 sm:max-w-[440px]">
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 text-sm font-semibold text-foreground">
          <CloudUpload className="h-4 w-4 text-indigo-400" />
          {t("IMPORT_SCHEMA_MODAL.IMPORT")}
        </DialogTitle>
        <DialogDescription className="text-xs text-muted-foreground/60">
          {t("IMPORT_SCHEMA_MODAL.IMPORT_SCHEMA_FROM_A_FILE")}
        </DialogDescription>
      </DialogHeader>

      {/* Warning card — same readable warning tokens as the rest of the app
          (see AccessEffectLine's "none" tier, and the accordion's own
          last-rule-set warning), not the raw amber palette at low opacity,
          which read as barely-visible pale text on a near-white card. */}
      <div className="flex flex-col gap-1.5 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2.5">
        <div className="flex items-center gap-2">
          <TriangleAlert className="h-3.5 w-3.5 shrink-0 text-warning-800" />
          <p className="text-xs font-semibold text-warning-800">{t("IMPORT_SCHEMA_MODAL.JSON_FORMAT")}</p>
        </div>
        <p className="text-xs text-warning-800">
          {t("IMPORT_SCHEMA_MODAL.PLEASE_DOWNLOAD_THE_JSON_TEMPLATE_AND")}
        </p>
      </div>

      {/* File uploader */}
      <FileUploader value={files} onValueChange={setFiles} dropzoneOptions={dropZoneConfig} className="relative my-1">
        <FileInput className="rounded-sm border border-dashed border-border/30 bg-muted/5 hover:bg-muted/10 transition-colors">
          <div className="flex w-full flex-col items-center justify-center py-5">
            <FileSvgDraw />
          </div>
        </FileInput>
        <FileUploaderContent>
          {files && files.length > 0 && files.map((file, i) => (
            <FileUploaderItem key={i} index={i}>
              <Paperclip className="h-4 w-4 stroke-current" />
              <span>{file.name}</span>
            </FileUploaderItem>
          ))}
        </FileUploaderContent>
      </FileUploader>

      <DialogFooter className="flex items-center justify-between gap-2">
        <button
          type="button"
          className="flex items-center gap-1.5 text-xs text-indigo-400/70 transition-colors hover:text-indigo-400"
          onClick={downloadTemplate}
        >
          <ArrowDownToLine className="h-3.5 w-3.5" />
          {t("IMPORT_SCHEMA_MODAL.TEMPLATE")}
        </button>
        <div className="flex gap-2">
          <Button variant="ghost" size="sm" className="border border-border/40 text-muted-foreground/70" onClick={onClose}>
            {t("common:CANCEL")}
          </Button>
          <Button
            size="sm"
            className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]"
            onClick={handleUpload}
            disabled={!files || files.length === 0 || isBusy}
          >
            {isBusy ? t("IMPORT_SCHEMA_MODAL.UPLOADING") : t("common:UPLOAD")}
          </Button>
        </div>
      </DialogFooter>
    </DialogContent>
  );
}
