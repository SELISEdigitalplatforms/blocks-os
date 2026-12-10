import { api } from "@/lib/http-client";
import { query } from "@/modules/logic/function-app/utils/query";
import type {
  ExportVersion,
  IExportSummary,
  IImportApplyRequest,
  IImportApplyResult,
  IImportFileContent,
  IImportPreview,
  ITransferProject,
  ITransferVersions,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

/** Paths under `api.logic` (base `/api/logic`). */
export const TRANSFER_ENDPOINTS = {
  EXPORT: "/functionapp/transfer/export",
  EXPORT_SUMMARY: "/functionapp/transfer/export/summary",
  IMPORT_ZIP: "/functionapp/transfer/import/zip",
  IMPORT_PROJECT: "/functionapp/transfer/import/project",
  IMPORT: "/functionapp/transfer/import",
  PROJECTS: "/functionapp/transfer/projects",
} as const;

/** Project export and import calls (the server checks every rule and right; the client only shows them). */
export class TransferService {
  private readonly http = api.logic;

  exportSummary = (version: ExportVersion): Promise<IExportSummary> =>
    this.http.get(`${TRANSFER_ENDPOINTS.EXPORT_SUMMARY}${query({ version })}`);

  /** The zip (the server answers `application/octet-stream`, so the client hands back a Blob). */
  exportZip = (version: ExportVersion): Promise<Blob> =>
    this.http.get(`${TRANSFER_ENDPOINTS.EXPORT}${query({ version })}`);

  previewZip = (file: File): Promise<IImportPreview> => {
    const form = new FormData();
    form.append("file", file, file.name);
    return this.http.post(TRANSFER_ENDPOINTS.IMPORT_ZIP, form);
  };

  previewProject = (projectId: string, version: string): Promise<IImportPreview> =>
    this.http.post(TRANSFER_ENDPOINTS.IMPORT_PROJECT, { projectId, version });

  getFile = (previewId: string, path: string): Promise<IImportFileContent> =>
    this.http.get(
      `${TRANSFER_ENDPOINTS.IMPORT}/${encodeURIComponent(previewId)}/file${query({ path })}`,
    );

  apply = (previewId: string, request: IImportApplyRequest): Promise<IImportApplyResult> =>
    this.http.post(`${TRANSFER_ENDPOINTS.IMPORT}/${encodeURIComponent(previewId)}/apply`, request);

  projects = (): Promise<ITransferProject[]> => this.http.get(TRANSFER_ENDPOINTS.PROJECTS);

  versions = (projectId: string): Promise<ITransferVersions> =>
    this.http.get(`${TRANSFER_ENDPOINTS.PROJECTS}/${encodeURIComponent(projectId)}/versions`);
}

export const transferService = new TransferService();
