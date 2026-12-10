import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { create } from "zustand";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { refreshWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { transferService } from "@/modules/logic/function-app/components/project-transfer/transfer.service";
import type {
  ExportVersion,
  IImportApplyRequest,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const TRANSFER_KEY = [FUNCTION_APP_QUERY_KEY, "transfer"];

interface ITransferDialogs {
  dialog: "export" | "import" | null;
  openExport: () => void;
  openImport: () => void;
  close: () => void;
}

/** Which transfer dialog is open (the More menu commands open them). */
export const useTransferDialogs = create<ITransferDialogs>((set) => ({
  dialog: null,
  openExport: () => set({ dialog: "export" }),
  openImport: () => set({ dialog: "import" }),
  close: () => set({ dialog: null }),
}));

export const useExportSummary = (version: ExportVersion | null) =>
  useQuery({
    queryKey: [...TRANSFER_KEY, "export-summary", version],
    queryFn: () => transferService.exportSummary(version as string),
    enabled: !!version,
    retry: false,
  });

/** Downloads the zip under the server's file name. */
export const useDownloadExport = () =>
  useMutation({
    mutationFn: async ({ version, fileName }: { version: ExportVersion; fileName: string }) => {
      const blob = await transferService.exportZip(version);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = fileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
      URL.revokeObjectURL(url);
    },
  });

export const useImportProjects = (enabled: boolean) =>
  useQuery({
    queryKey: [...TRANSFER_KEY, "projects"],
    queryFn: () => transferService.projects(),
    enabled,
    staleTime: 30_000,
  });

export const useProjectVersions = (projectId: string | null) =>
  useQuery({
    queryKey: [...TRANSFER_KEY, "versions", projectId],
    queryFn: () => transferService.versions(projectId as string),
    enabled: !!projectId,
    retry: false,
  });

export const usePreviewZip = () =>
  useMutation({ mutationFn: (file: File) => transferService.previewZip(file) });

export const usePreviewProject = () =>
  useMutation({
    mutationFn: ({ projectId, version }: { projectId: string; version: string }) =>
      transferService.previewProject(projectId, version),
  });

/** Both sides of one file of the review (fetched when its card is open). */
export const useImportFile = (previewId: string, path: string, enabled: boolean) =>
  useQuery({
    queryKey: [...TRANSFER_KEY, "file", previewId, path],
    queryFn: () => transferService.getFile(previewId, path),
    enabled,
    staleTime: Infinity,
    retry: false,
  });

/** Applies the review; the draft, its diff and its files are read again afterwards. */
export const useApplyImport = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ previewId, request }: { previewId: string; request: IImportApplyRequest }) =>
      transferService.apply(previewId, request),
    onSuccess: () => refreshWorkspace(queryClient),
  });
};
