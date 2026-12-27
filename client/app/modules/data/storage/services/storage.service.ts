import { http } from "@/modules/data/lib/http";
import { StorageConfiguration } from "@/modules/data/storage/services/storage-configuration.service";
import { StorageFile } from "@/modules/data/storage/services/storage-file.service";
import { STORAGE_FILE_ENDPOINTS } from "@/modules/data/storage/constants/endpoint.constant";
import {
  IPublicCertificatePayload,
  IUploadFileToLocalStorage,
  IUploadFileToLocalStorageResponse,
  IUploadImagePayload,
} from "@/modules/data/storage/models/storage.model";

export class StorageService {
  constructor(
    public configuration: StorageConfiguration,
    public file: StorageFile,
  ) { }

  uploadFile(payload: IUploadImagePayload): Promise<unknown> {
    // Provider-required headers (e.g. Azure's blob-type header) now come from the pre-signed-URL
    // response instead of being hard-coded here, so this call works unchanged for any provider.
    return http.put(
      payload.url,
      payload.file,
      {
        "Content-Type": payload.file.type,
        ...payload.headers,
      },
      { skipBlocksKey: true, absoluteUrl: true, withCredentials: false },
    );
  }

  uploadFileToLocalStorage(
    payload: IUploadFileToLocalStorage,
  ): Promise<IUploadFileToLocalStorageResponse> {
    const formData = (Object.keys(payload) as (keyof IUploadFileToLocalStorage)[]).reduce(
      (acc, key) => {
        const value = payload[key];
        if (value === undefined) return acc;
        if (value instanceof Blob) acc.append(key, value);
        // The server reads tags as a JSON array; an empty form value would be refused as missing.
        else acc.append(key, Array.isArray(value) ? JSON.stringify(value) : value);
        return acc;
      },
      new FormData(),
    );
    return http.post(STORAGE_FILE_ENDPOINTS.UPLOAD_TO_LOCAL_STORAGE, formData);
  }

  uploadPublicCertificateFile(
    payload: IPublicCertificatePayload,
  ): Promise<{ downloadUrl: string }> {
    const formData = new FormData();

    formData.append(
      "Certificate",
      payload.file,
      (payload.file as File)?.name ?? "public-certificate.pfx",
    );
    return http.post(
      `${STORAGE_FILE_ENDPOINTS.UPLOAD_PUBLIC_CERTIFICATE}?TenantId=${payload.TenantId}&IsThirdParty=true`,
      formData,
      { Accept: "*/*" },
    );
  }
}

export const storageService = new StorageService(new StorageConfiguration(), new StorageFile());
