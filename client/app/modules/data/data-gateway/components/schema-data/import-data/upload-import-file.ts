import { ModuleName } from "@/constants/modules.constants";
import type {
  ICompleteUploadPayload,
  ICompleteUploadResponse,
  IGetPreSignedUrlForUploadPayload,
  IGetPreSignedUrlForUploadResponse,
} from "@/modules/data/storage/models/storage.model";

/** Server codes for a file over Storage's limit: refused at presign, or rejected at completion. */
const DECLARED_SIZE_EXCEEDS_MAXIMUM = "declared_size_exceeds_maximum_allowed";
const ACTUAL_SIZE_EXCEEDS_MAXIMUM = "actual_size_exceeds_maximum_allowed";
const FORBIDDEN = "forbidden";

/** Why the upload stopped; each has its own text (§6.3). */
export type UploadFailure = "storage-limit" | "forbidden" | "refused" | "upload-failed";

export type UploadResult = { ok: true; fileId: string } | { ok: false; reason: UploadFailure };

/** The Storage calls the upload makes, as the Storage hooks provide them. */
export interface UploadSteps {
  projectKey: string;
  presign: (
    payload: IGetPreSignedUrlForUploadPayload,
  ) => Promise<IGetPreSignedUrlForUploadResponse>;
  put: (payload: {
    url: string;
    file: File;
    headers?: Record<string, string> | null;
  }) => Promise<unknown>;
  complete: (payload: ICompleteUploadPayload) => Promise<ICompleteUploadResponse>;
  /** False once the user cancelled: no further request is sent. */
  shouldContinue?: () => boolean;
}

const errorsOf = (value: unknown): Record<string, unknown> => {
  const errors =
    typeof value === "object" && value !== null
      ? (value as { errors?: unknown }).errors
      : undefined;
  return typeof errors === "object" && errors !== null ? (errors as Record<string, unknown>) : {};
};

const statusOf = (value: unknown): number | undefined => {
  const status =
    typeof value === "object" && value !== null
      ? (value as { status?: unknown }).status
      : undefined;
  return typeof status === "number" ? status : undefined;
};

/** The reason of a refused presign: an answer with `isSuccess` false, or a thrown HTTP error. */
function presignRefusal(refusal: unknown): UploadFailure {
  const errors = errorsOf(refusal);
  if (errors.SizeInBytes === DECLARED_SIZE_EXCEEDS_MAXIMUM) return "storage-limit";
  if (errors.access === FORBIDDEN || statusOf(refusal) === 403) return "forbidden";
  return "refused";
}

/** Best-effort SHA-256 of the file, as the Storage upload modal sends it; undefined when hashing is unavailable. */
async function sha256Hex(file: File): Promise<string | undefined> {
  try {
    const digest = await crypto.subtle.digest("SHA-256", await file.arrayBuffer());
    return Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, "0")).join(
      "",
    );
  } catch {
    return undefined;
  }
}

type ReadyUpload = IGetPreSignedUrlForUploadResponse & { fileId: string; uploadUrl: string };

async function presignUpload(
  file: File,
  projectKey: string,
  checksum: string | undefined,
  presign: UploadSteps["presign"],
): Promise<ReadyUpload | { ok: false; reason: UploadFailure }> {
  let presigned: IGetPreSignedUrlForUploadResponse;
  try {
    presigned = await presign({
      itemId: "",
      name: file.name,
      projectKey,
      configurationName: "Default",
      accessModifier: "Private",
      objectAccessLevel: undefined,
      metaData: "",
      parentDirectoryId: "",
      tags: "",
      moduleName: ModuleName.DataGateway,
      sizeInBytes: file.size,
      contentType: file.type || "application/json",
      checksum,
      checksumAlgorithm: checksum ? "SHA256" : undefined,
    });
  } catch (error) {
    return { ok: false, reason: presignRefusal(error) };
  }
  if (!presigned?.isSuccess || !presigned.fileId || !presigned.uploadUrl) {
    return { ok: false, reason: presignRefusal(presigned) };
  }
  return presigned as ReadyUpload;
}

/** Completes the upload; a refusal is returned, and null when Storage verified the file. */
async function completeUpload(
  fileId: string,
  fileVersionId: string,
  complete: UploadSteps["complete"],
): Promise<{ ok: false; reason: UploadFailure } | null> {
  let completion: ICompleteUploadResponse;
  try {
    completion = await complete({ fileId, fileVersionId });
  } catch {
    return { ok: false, reason: "refused" };
  }
  if (completion?.verificationStatus === "Verified") return null;
  return {
    ok: false,
    reason:
      completion?.rejectionReason === ACTUAL_SIZE_EXCEEDS_MAXIMUM ? "storage-limit" : "refused",
  };
}

/**
 * Uploads the import file to the project's Storage as a Private file in the Data Gateway folder (§6.3): presign with the
 * declared size, PUT the bytes, and complete the upload when Storage requires it. The file id is returned only when the
 * upload is done and, if completion ran, verified. Nothing is deleted on a later failure (D19).
 */
export async function uploadImportFile(
  file: File,
  steps: UploadSteps,
): Promise<UploadResult | null> {
  const proceed = steps.shouldContinue ?? (() => true);
  const checksum = await sha256Hex(file);
  if (!proceed()) return null;

  const presigned = await presignUpload(file, steps.projectKey, checksum, steps.presign);
  if ("reason" in presigned) return presigned;
  if (!proceed()) return null;

  try {
    // The PUT's Content-Type matches the declared one, also for a file the browser gave no type.
    const typed = file.type ? file : new File([file], file.name, { type: "application/json" });
    await steps.put({ url: presigned.uploadUrl, file: typed, headers: presigned.requiredHeaders });
  } catch {
    return { ok: false, reason: "upload-failed" };
  }

  if (presigned.uploadCompletionRequired && presigned.fileVersionId) {
    if (!proceed()) return null;
    const refusal = await completeUpload(presigned.fileId, presigned.fileVersionId, steps.complete);
    if (refusal) return refusal;
  }
  return { ok: true, fileId: presigned.fileId };
}
