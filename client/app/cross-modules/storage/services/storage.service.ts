import { http } from "@/lib/http/http-client";
import { StorageConfiguration } from "./storage-configuration.service";
import { StorageFile } from "./storage-file.service";
import { STORAGE_FILE_ENDPOINTS } from "../constants/endpoint.constant";
import {
  ICreateDirectoryPayload,
  ICreateDirectoryResponse,
  ICreateDmsFolderPayload,
  IGetDmsFileAndFolderPayload,
  IGetDmsFileAndFolderResponse,
  IPublicCertificatePayload,
  IUploadDmsFilePayload,
  IUploadDmsFileResponse,
  IUploadFileToLocalStorage,
  IUploadFileToLocalStorageResponse,
  IUploadImagePayload,
} from "../models/storage.model";

export class StorageService {
  constructor(
    public configuration: StorageConfiguration,
    public file: StorageFile,
  ) {}

  uploadFile(payload: IUploadImagePayload): Promise<unknown> {
    return http.put(
      payload.url,
      payload.file,
      {
        "Content-Type": payload.file.type,
        "x-ms-blob-type": "Blockblob",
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
    return http.post(STORAGE_FILE_ENDPOINTS.UPLOAD_TO_LOCAL_STORAGE, formData, undefined, {
      absoluteUrl: true,
    });
  }

  /**
   * Uploads a public file to the project's Default storage when that is SFTP. SFTP has no pre-signed
   * upload URL, so the file goes through the server instead.
   */
  uploadPublicFileToSftp(file: File, projectKey: string) {
    return this.uploadFileToLocalStorage({
      File: file,
      Name: file.name,
      ProjectKey: projectKey,
      ConfigurationName: "Default",
      AccessModifier: "Public",
      ParentDirectoryId: "",
      MetaData: "{}",
      Tags: [],
    });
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
    const providerRef = payload.ProviderRef
      ? `&ProviderRef=${encodeURIComponent(payload.ProviderRef)}`
      : "";

    return http.post(
      `${STORAGE_FILE_ENDPOINTS.UPLOAD_PUBLIC_CERTIFICATE}?TenantId=${payload.TenantId}&IsThirdParty=true${providerRef}`,
      formData,
      { Accept: "*/*" },
      { absoluteUrl: true },
    );
  }

  getFilesAndFolders(payload: IGetDmsFileAndFolderPayload): Promise<IGetDmsFileAndFolderResponse> {
    return http.post(STORAGE_FILE_ENDPOINTS.GET_DMS_FILE_AND_FOLDER, payload, undefined, {
      absoluteUrl: true,
    });
  }

  uploadDmsFile(payload: IUploadDmsFilePayload): Promise<IUploadDmsFileResponse> {
    return http.post(STORAGE_FILE_ENDPOINTS.UPLOAD_DMS_FILE, payload, undefined, {
      absoluteUrl: true,
    });
  }

  createDirectory(payload: ICreateDirectoryPayload): Promise<ICreateDirectoryResponse> {
    return http.post(STORAGE_FILE_ENDPOINTS.CREATE_DIRECTORY, payload, undefined, {
      absoluteUrl: true,
    });
  }

  createDmsFolder(payload: ICreateDmsFolderPayload): Promise<IUploadDmsFileResponse> {
    return http.post(STORAGE_FILE_ENDPOINTS.CREATE_FOLDER, payload, undefined, {
      absoluteUrl: true,
    });
  }
}

export const storageService = new StorageService(new StorageConfiguration(), new StorageFile());
