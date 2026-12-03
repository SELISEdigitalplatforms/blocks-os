import { expect, type APIRequestContext } from "@playwright/test";
import type { ConsoleApi } from "./console-api";

/**
 * Storage files for fixtures, stored with the console's own upload calls as the signed-in user (the Storage
 * page's Upload dialog, client upload-dms-file-modal.tsx): get-pre-signed-url-for-upload → PUT the bytes to the
 * provider URL with its required headers → complete-upload when the server asks for it. No configuration name
 * means the project's default storage configuration (GetPreSignedUrlForUploadRequestValidator), the same one a
 * workflow step reads from. No URL, token or file content is ever printed.
 */
export type StorageFixtureFile = { name: string; mimeType: string; buffer: Buffer };

/**
 * Stores `file` with `request` for the provider PUT (Private, Organization object access: readable by the workflow
 * service principal) and returns its id. `parentDirectoryId` places it in that directory; the default (empty) lets
 * the server put it in the module's default directory, as before.
 */
export async function uploadStorageFile(
  api: ConsoleApi,
  request: APIRequestContext,
  file: StorageFixtureFile,
  options: { parentDirectoryId?: string } = {},
): Promise<string> {
  const presign = await api.post("/api/data/files/get-pre-signed-url-for-upload", {
    name: file.name,
    projectKey: api.blocksKey,
    accessModifier: "Private",
    objectAccessLevel: "Organization",
    metaData: "",
    parentDirectoryId: options.parentDirectoryId ?? "",
    tags: "",
    // ModuleName.DefaultCloud (client constants/modules.constants.ts), as the Upload dialog sends.
    moduleName: 3,
    sizeInBytes: file.buffer.length,
    contentType: file.mimeType,
  });
  expect(
    presign.ok(),
    `get-pre-signed-url-for-upload answered HTTP ${presign.status()}`,
  ).toBeTruthy();
  const session = (await presign.json()) as {
    isSuccess?: boolean;
    errors?: unknown;
    fileId?: string;
    uploadUrl?: string;
    fileVersionId?: string;
    requiredHeaders?: Record<string, string> | null;
    uploadCompletionRequired?: boolean;
  };
  expect(
    session.isSuccess && session.fileId && session.uploadUrl,
    `upload session for ${file.name} (errors: ${JSON.stringify(session.errors ?? null)})`,
  ).toBeTruthy();

  // The provider URL is pre-signed: no console cookie or tenant key goes with the bytes (storage.service.ts).
  const put = await request.put(session.uploadUrl!, {
    headers: { "Content-Type": file.mimeType, ...(session.requiredHeaders ?? {}) },
    data: file.buffer,
  });
  expect(
    put.ok(),
    `the storage provider answered HTTP ${put.status()} for ${file.name}`,
  ).toBeTruthy();

  if (session.uploadCompletionRequired && session.fileVersionId) {
    const done = await api.post("/api/data/files/complete-upload", {
      fileId: session.fileId,
      fileVersionId: session.fileVersionId,
    });
    const completion = (await done.json().catch(() => ({}))) as { verificationStatus?: string };
    expect(completion.verificationStatus, `complete-upload for ${file.name}`).toBe("Verified");
  }
  return session.fileId!;
}

/** Storage's own view of a stored file (get-file): its name and size. */
export async function readStorageFileInfo(
  api: ConsoleApi,
  fileId: string,
): Promise<{ name?: string; sizeInBytes?: number }> {
  const info = await api.get(
    `/api/data/files/get-file?FileId=${encodeURIComponent(fileId)}&ProjectKey=${encodeURIComponent(api.blocksKey)}&ConfigurationName=`,
  );
  expect(info.ok(), `get-file answered HTTP ${info.status()}`).toBeTruthy();
  const body = (await info.json()) as { name?: string; sizeInBytes?: number };
  return { name: body.name, sizeInBytes: body.sizeInBytes };
}

/** Storage's delete-file call, as the Storage page's Delete action. */
export async function deleteStorageFile(api: ConsoleApi, fileId: string): Promise<void> {
  const deleted = await api.post("/api/data/files/delete-file", {
    fileId,
    projectKey: api.blocksKey,
  });
  expect(deleted.ok(), `delete-file answered HTTP ${deleted.status()}`).toBeTruthy();
  const body = (await deleted.json().catch(() => ({}))) as { isSuccess?: boolean };
  expect(body.isSuccess, "delete-file succeeded").toBe(true);
}
