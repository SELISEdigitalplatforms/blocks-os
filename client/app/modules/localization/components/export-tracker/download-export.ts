import { storageService } from "@blocks-storage/services/storage.service";

/**
 * Asks Storage for a fresh download URL of an exported file and clicks a hidden link to it. The URL (signed for
 * new, Private exports) is used once and never kept or logged. Throws when Storage gives no URL.
 */
export async function downloadExportFile(
  fileId: string,
  projectKey: string,
  fileName: string,
): Promise<void> {
  const file = await storageService.file.getFilesDownloadUrl({ fileId, projectKey });
  if (!file?.url) {
    throw new Error("No download URL");
  }
  const link = document.createElement("a");
  link.href = file.url;
  link.download = fileName || file.name || "";
  link.rel = "noopener";
  document.body.appendChild(link);
  link.click();
  link.remove();
}
