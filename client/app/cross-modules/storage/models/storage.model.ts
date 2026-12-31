import type { LinkedSecretStatus } from "@/cross-modules/secrets/models/secret.model";
import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.storage";

// "Azure"
export type StorageStrategyType = "AWS" | "Azure" | "SftpStorage" | "S3Compatible";

export interface StorageStrategyOption {
  id: string;
  label: string;
  value: StorageStrategyType;
}

export const STORAGE_STRATEGIES: StorageStrategyOption[] = [
  { id: "aws", label: "AWS", value: "AWS" },
  { id: "azure", label: "Azure", value: "Azure" },
  { id: "sftp", label: "SFTP", value: "SftpStorage" },
  { id: "s3compatible", label: "AWS S3 Compatible", value: "S3Compatible" },
];
/**
 * State of each secret of a configuration, from the server. A secret value (or a masked one) is
 * never returned; "none" = not set for this provider.
 */
export interface IStorageSecretStatuses {
  connectionStringStatus: LinkedSecretStatus;
  secretKeyStatus: LinkedSecretStatus;
  accessKeyStatus: LinkedSecretStatus;
  passwordStatus: LinkedSecretStatus;
  sftpSecretKeyStatus: LinkedSecretStatus;
}

export type StorageSecretStatusKey = keyof IStorageSecretStatuses;

/** The secrets each provider uses, in display order. */
export const getStorageSecretFields = (): Record<
  StorageStrategyType,
  { key: StorageSecretStatusKey; label: string }[]
> => ({
  AWS: [
    { key: "accessKeyStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.ACCESS_KEY") },
    { key: "secretKeyStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.SECRET_KEY") },
  ],
  Azure: [
    {
      key: "connectionStringStatus",
      label: tStatic(I18N_MODULE, "STORAGE_MODEL.CONNECTION_STRING"),
    },
  ],
  SftpStorage: [
    { key: "passwordStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.PASSWORD") },
    { key: "sftpSecretKeyStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.SFTP_SECRET_KEY") },
  ],
  S3Compatible: [
    { key: "accessKeyStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.ACCESS_KEY") },
    { key: "secretKeyStatus", label: tStatic(I18N_MODULE, "STORAGE_MODEL.SECRET_KEY") },
  ],
});

export interface IStorageConfiguration extends IStorageSecretStatuses {
  storageStrategy: StorageStrategyType;
  cloudStorageRegionEndPoint: string | null;
  createdBy: string;
  createdDate: string;
  itemId: string;
  lastUpdatedBy: string;
  lastUpdatedDate: string;
  name: string;
  organizationIds: string[];
  tags: string[];
  host: string | null;
  port: string | null;
  userName: string | null;
  remoteBasePath: string | null;
  /** SFTP only: the host key fingerprints the server may present; empty when its key is not checked. */
  hostKeyFingerprint?: string | null;
  /**
   * The project's copy of the platform default: files go to the Blocks platform's own storage with
   * its credentials, so the provider and secret statuses on this row are not the ones in use.
   */
  isPlatformManaged?: boolean;
  /**
   * Phase 1 upload-security fields. Optional because a configuration predating Phase 1, or one
   * that never set these, omits them - callers must fall back to the same documented defaults
   * the backend itself uses when they are absent.
   */
  uploadUrlExpirySeconds?: number;
  downloadUrlExpirySeconds?: number;
  maxFileSizeInBytes?: number;
  uploadCompletionRequiredFor?: ("Public" | "Private")[];
}

/** The upload/verification settings, the only part of a configuration an update may change. */
export interface IStorageConfigurationMutableSettings {
  uploadUrlExpirySeconds: number;
  downloadUrlExpirySeconds: number;
  maxFileSizeInBytes: number;
  uploadCompletionRequiredFor: ("Public" | "Private")[];
  /** SFTP only. Left out, the server keeps the stored value; empty removes it. */
  hostKeyFingerprint?: string;
}

/** A brand new configuration: the only request that may set a provider identity and its credentials. */
export interface IStorageConfigurationCreatePayload extends IStorageConfigurationMutableSettings {
  name: string;
  projectKey: string;
  storageStrategy: StorageStrategyType;
  secretKey: string | null;
  accessKey: string | null;
  cloudStorageRegionEndPoint: string | null;
  connectionString: string | null;
  updateRequest: false;
  itemId: null;
  host: string | null;
  port: string | null;
  userName: string | null;
  password: string | null;
  remoteBasePath: string | null;
}

/**
 * An update carries nothing but the settings it is allowed to change, plus what identifies the
 * configuration being changed. The name, provider and credentials are deliberately absent: the
 * server ignores them on an update anyway, and the read endpoint never returns a secret.
 */
export interface IStorageConfigurationUpdatePayload extends IStorageConfigurationMutableSettings {
  projectKey: string;
  updateRequest: true;
  itemId: string;
}

export type IStorageConfigurationSavePayload =
  IStorageConfigurationCreatePayload | IStorageConfigurationUpdatePayload;
/** What a connection test needs: the typed address and login, or the id of a saved configuration. */
export type IStorageConnectionTestPayload = { hostKeyFingerprint: string } & (
  | {
      updateRequest: false;
      storageStrategy: "SftpStorage";
      host: string | null;
      port: string | null;
      userName: string | null;
      password: string | null;
      remoteBasePath: string | null;
    }
  | { updateRequest: true; itemId: string }
);

export type StorageConnectionTestStatus =
  "connected" | "server_not_reached" | "host_key_refused" | "login_refused" | "folder_not_writable";

export interface IStorageConnectionTestResponse {
  isSuccess: boolean;
  /** Null when a field was refused before a connection was tried; see `errors`. */
  status: StorageConnectionTestStatus | null;
  /** The host key the server presented. */
  hostKeyFingerprint: string | null;
  errors: Record<string, string> | null;
}

export interface IStorageConfigurationDeletePayload {
  projectKey: string;
  configurationName: string;
}

export interface IGetPreSignedUrlForUploadPayload {
  itemId?: string;
  name: string;
  configurationName: string;
  projectKey?: string;
  metaData: string;
  parentDirectoryId: string | null;
  tags: string;
  accessModifier: string;
  agentId?: string;
  additionalProperties?: Record<string, unknown>;
  moduleName: number;
}

/** Mirrors `Storage.DomainService.Enums.FileVerificationStatus` server-side. */
export type FileVerificationStatus = "Unverified" | "Quarantined" | "Verified" | "Rejected";

export interface IGetPreSignedUrlForUploadResponse {
  errors: null | unknown;
  isSuccess: boolean;
  fileId: string;
  uploadUrl: string;
  /** Identifies the exact version this upload created; required to call `completeUpload` when completion is required. */
  fileVersionId?: string;
  uploadUrlExpiresAtUtc?: string | null;
  /** Headers the client must send with the provider PUT (e.g. Azure's blob-type header). */
  requiredHeaders?: Record<string, string> | null;
  /** True when the client must call `completeUpload` after the provider PUT succeeds. */
  uploadCompletionRequired?: boolean;
  verificationStatus?: FileVerificationStatus;
}

export interface ICompleteUploadPayload {
  fileId: string;
  fileVersionId: string;
}

export interface ICompleteUploadResponse {
  errors: null | unknown;
  isSuccess: boolean;
  fileId: string;
  fileVersionId: string;
  verificationStatus: FileVerificationStatus;
  /** Safe, non-sensitive explanation set only when `verificationStatus` is "Rejected". */
  rejectionReason?: string | null;
}

export interface IGetFileByFileIDPayload {
  itemId: string;
  /** Not on the server contract -- the tenant comes from the caller's token. */
  projectKey?: string;
  configurationName?: string;
}

export interface IGetFileByFileIDResponse {
  url: string;
  accessModifier: number;
  itemId: string;
  tags: string[];
  metaData: Record<string, unknown>;
  name: string;
  parentDirectoryID: string;
  systemName: string;
  type: number;
  typeString: string;
  createDate: string;
  createdBy: string;
  language: string;
  tenantId: string;
  sizeInBytes: number;
  /** When `url` is a provider-signed URL, when it stops working. Null for an intentionally anonymous (never-expiring) Public URL. */
  downloadUrlExpiresAtUtc?: string | null;
  errors: unknown;
  isSuccess: boolean;
}
export interface IUploadImagePayload {
  url: string;
  file: File | Blob;
}

export interface IPublicCertificatePayload {
  TenantId: string;
  file: File;
  /**
   * Which external provider the certificate belongs to. The blob name is derived from it, so
   * without it every provider on a tenant shares one slot and each upload replaces the previous
   * provider's certificate.
   */
  ProviderRef?: string;
}

/** The answer to a pre-signed upload request when the storage is SFTP: upload through the server instead. */
export const needsSftpUpload = (response: { isSuccess: boolean; errors: unknown }) =>
  !response.isSuccess &&
  (response.errors as Record<string, unknown> | null)?.StorageStrategy ===
    "pre_signed_upload_not_supported";

export interface IUploadFileToLocalStorageResponse {
  isSuccess: boolean;
  fileId: string;
  errors: Record<string, string> | null;
}

export interface IUploadFileToLocalStorage {
  ItemId?: string;
  File: File;
  MetaData: string;
  Name: string;
  ParentDirectoryId: string;
  Tags: string[];
  AccessModifier: string;
  ConfigurationName: string;
  ProjectKey: string;
}

export interface IDeleteResourceBasePayload {
  /** Not on the server contract -- the tenant comes from the caller's token. */
  projectKey?: string;
  configurationName?: string;
}

export interface IDeleteFilePayload extends IDeleteResourceBasePayload {
  fileId: string;
}

export interface IDeleteFolderPayload extends IDeleteResourceBasePayload {
  folderId: string;
}
export interface IDeleteResourceResponse {
  errors: unknown;
  isSuccess: boolean;
}

export interface IGetFilesInfoPayload {
  page: number;
  pageSize: number;
  sort: {
    property: string;
    isDescending: boolean;
  };
  filter?: {
    /** Exact match, not a substring search. */
    name?: string;
    tenantId?: string;
    /**
     * Each entry becomes an `AdditionalProperties.<key> == <value>` term,
     * AND-ed together -- the one server-side way to select a subset of files.
     */
    additionalProperties?: Record<string, string>;
  };
}

/**
 * The current Logic storage API resolves files from the authenticated project.
 * It requires a fileIds array (empty for the root library) and accepts a
 * storage configuration rather than the
 * retired, server-side paginated GetFilesInfo request.
 */
export interface IGetFilesPayload {
  fileIds: string[];
  configurationName?: string;
}

export interface IStorageFileResponse {
  itemId: string;
  name: string;
  url: string;
  sizeInBytes?: number;
  /**
   * Directory the file lives in. The live /Storage API exposes no endpoint
   * that creates a directory, so this is the only way a client can discover a
   * usable one.
   */
  parentDirectoryID?: string;
  /**
   * Tags stamped at upload. GetFiles takes no filter inputs, so tags are the
   * only marker a caller can both write and read back -- AdditionalProperties
   * is persisted but absent from this response.
   */
  tags?: string[];
  /** Owning tenant, resolved server-side from the caller's token. */
  tenantId?: string;
}

export type IFile = {
  url: string;
  tenantId: string;
  accessModifier: number;
  metaData: {
    additionalProp1: {
      type: string;
      value: string;
    };
    additionalProp2: {
      type: string;
      value: string;
    };
    additionalProp3: {
      type: string;
      value: string;
    };
  };
  additionalProperties: Record<string, string>;
  name: string;
  parentDirectoryID: string;
  systemName: string;
  type: number;
  typeString: string;
  currentVersion: number;
  itemId: string;
};

export interface IGetFilesInfoResponse {
  data: IFile[];
  errors: unknown;
  totalCount: number;
  //  itemId: string;
}

export interface IUpdateFileAdditionalInfoPayload {
  itemId: string;
  additionalProperties: Record<string, unknown>;
  projectKey: string;
}

export interface IUpdateFileAdditionalInfoResponse {
  data?: IFile[];

  errors: unknown;
  isSuccess: boolean;
}

export interface IGetDmsFileAndFolderPayload {
  parentId?: string;
  configurationName: string;
  projectKey: string;
  searchKey?: string;
  moduleName?: string;
  skip: number;
  take: number;
}

/**
 * The kind of node represented by a document-management entry.
 */
export enum DmsItemType {
  /** A leaf node holding uploaded file content. */
  File = 1,
  /** A directory node that may contain other files or folders. */
  Folder = 2,
}

export interface IDmsFileAndFolderInfo {
  parentId: string;
  type: DmsItemType;
  name: string;
  fileStorageId: string;
  extension: string;
  sizeInBytes: string;
  version: number;
  description: string;
  itemId: string;
  lastUpdatedDate: string;
}

export interface IGetDmsFileAndFolderResponse {
  dmsFileAndFolderInfos: IDmsFileAndFolderInfo[];
  totalCount: number;
}

export interface IDmsMetaDataItem {
  type: string;
  value: string;
}

export interface IDmsUploadItem {
  artifactName: string;
  description: string;
  parentId: string;
  tags: string[];
  metaData: Record<string, IDmsMetaDataItem>;
  organizationId: string;
  fileStorageId: string;
  configurationName: string;
}

export interface IUploadDmsFilePayload {
  upload: IDmsUploadItem[];
  projectKey: string;
  name?: string;
}

export interface IUploadDmsFileResult {
  fileStorageId: string;
  success: boolean;
}

export interface IUploadDmsFileResponse {
  result: IUploadDmsFileResult[];
  message: string;
  httpStatusCode: number;
}

export interface IDmsMetaDataValue {
  type: string;
  value: string;
}

export interface ICreateDmsFolderPayload {
  artifactName: string;
  description: string;
  parentId: string;
  tags: string[];
  metaData: {
    additionalProp1?: IDmsMetaDataValue;
    additionalProp2?: IDmsMetaDataValue;
    additionalProp3?: IDmsMetaDataValue;
    [key: string]: IDmsMetaDataValue | undefined;
  };
  organizationId: string;
  fileStorageId: string;
  projectKey: string;
  configurationName: string;
}

/** Mirrors DomainService.Storage.Dms.CreateDirectoryRequest. */
export interface ICreateDirectoryPayload {
  name: string;
  /** Blank creates the directory at the root of the tenant. */
  parentDirectoryId?: string;
  description?: string;
  configurationName?: string;
  moduleName?: number;
  allowedFileExtensions?: string[];
}

/** DirectoryOperationResult: Status is "Succeeded" when DirectoryId is set. */
export interface ICreateDirectoryResponse {
  status?: string;
  directoryId?: string;
}
