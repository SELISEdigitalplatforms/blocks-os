import type { HttpClient } from "@/lib/http-client";
import type {
  ImportPreview,
  ImportRowChoice,
  JsonValue,
  UnwrappedEnvelope,
} from "@/components/import-review/data-transfer.types";

/*
 * The import requests every transfer area shares: the file goes Private to project storage first (like Data
 * Gateway), then the server previews the stored file and the import job reads it from there.
 */

/** The answer of `<Area>ImportUploadUrl`: where to put the file. */
export type TransferUpload = {
  fileId: string;
  uploadUrl: string;
  headers?: Record<string, string> | null;
  /** Set when storage needs the upload completed: the first preview completes it. */
  fileVersionId?: string | null;
};

/** The stored file a preview reads. */
export type TransferStoredFile = {
  fileId: string;
  fileVersionId?: string | null;
};

/** The preview of a stored file: its envelope (read-only), one row per item, and the fingerprint to apply with. */
export type TransferImportPreview<TItem = Record<string, JsonValue>> = UnwrappedEnvelope<TItem> &
  ImportPreview & {
    fileId: string;
    /** The SHA-256 of the file: sent back with apply, so a file replaced after the review is refused. */
    contentHash: string;
    rowChoice: "tickOnly" | "updateCopySkip";
  };

export type TransferApplyRequest = {
  fileId: string;
  contentHash: string;
  rows: ImportRowChoice[];
};

export type TransferImportEndpoints = {
  uploadUrl: string;
  preview: string;
  apply: string;
};

/** The apply answers that mean "review again": the file or the items here changed since the preview. */
export const TRANSFER_REVIEW_AGAIN_CODES: ReadonlySet<string> = new Set([
  "FILE_CHANGED",
  "CHANGED_AFTER_PREVIEW",
]);

/** The three import calls of one area, on that area's client. */
export const createTransferImportApi = <TItem, TStarted>(
  client: HttpClient,
  endpoints: TransferImportEndpoints,
) => ({
  /** Puts the file in project storage and answers where it is. */
  upload: async (file: File): Promise<TransferStoredFile> => {
    const upload = await client.post<TransferUpload>(endpoints.uploadUrl, {
      fileName: file.name,
      size: file.size,
    });
    await client.put(
      upload.uploadUrl,
      file,
      { "Content-Type": file.type || "application/json", ...upload.headers },
      { skipBlocksKey: true, absoluteUrl: true, withCredentials: false },
    );
    return { fileId: upload.fileId, fileVersionId: upload.fileVersionId ?? null };
  },
  preview: (file: TransferStoredFile): Promise<TransferImportPreview<TItem>> =>
    client.post(endpoints.preview, file),
  apply: (request: TransferApplyRequest): Promise<TStarted> =>
    client.post(endpoints.apply, request),
});

export type TransferExportRequest = {
  /** The chosen ids; none exports all. */
  itemIds?: string[];
};

export type TransferJobStarted = { jobId: string; status: string };

/** Export start and the import calls of one area. */
export type TransferAreaApi = {
  startExport: (request: TransferExportRequest) => Promise<TransferJobStarted>;
  imports: ReturnType<typeof createTransferImportApi<unknown, TransferJobStarted>>;
};

/**
 * The calls of an area on the shared endpoints <code>{base}/Export</code>, <code>ImportUploadUrl</code>,
 * <code>ImportPreview</code> and <code>ImportApply</code>, e.g. base <code>/LocalizationTransfer</code>.
 */
export const createTransferAreaApi = (client: HttpClient, base: string): TransferAreaApi => ({
  startExport: (request) => client.post(`${base}/Export`, request),
  imports: createTransferImportApi<unknown, TransferJobStarted>(client, {
    uploadUrl: `${base}/ImportUploadUrl`,
    preview: `${base}/ImportPreview`,
    apply: `${base}/ImportApply`,
  }),
});
