import { useGetStorageConfigurations } from "@blocks-storage/hooks/use-storage-configuration";
import type { IStorageConfiguration } from "@blocks-storage/models/storage.model";
import { BYTES_PER_MB } from "./import-keys-errors";

/**
 * The largest file the import takes: the server's `UilmImportLimits.MaxFileBytes` (#305 §6.1). The
 * benchmark set it (49 MB); this constant and the "49 MB" texts change together.
 */
export const IMPORT_KEYS_MAX_FILE_SIZE = 49 * 1024 * 1024;

/** Storage's limit for a configuration without one (`Constants.DefaultMaxFileSizeInBytes`). */
export const STORAGE_DEFAULT_MAX_FILE_SIZE = 5 * BYTES_PER_MB;

/** No Storage configuration takes files over 100 MB (`Constants.MaxUploadSizeInBytes`). */
export const STORAGE_MAX_FILE_SIZE_CEILING = 100 * BYTES_PER_MB;

/** The configuration the import uploads to. */
export const IMPORT_STORAGE_CONFIGURATION = "Default";

export interface ImportKeysFileLimit {
  /** The largest file the dialog accepts: min(storage limit, import limit). */
  maxBytes: number;
  /** The Default configuration's limit, or null when it cannot be read. */
  storageBytes: number | null;
  /** Whether the storage limit, not the import limit, decides `maxBytes`. */
  storageBound: boolean;
}

/** The storage limit of a configuration: its own if set, else Storage's default, never over the ceiling. */
export const storageLimitOf = (configuration: Pick<IStorageConfiguration, "maxFileSizeInBytes">) =>
  Math.min(
    configuration.maxFileSizeInBytes && configuration.maxFileSizeInBytes > 0
      ? configuration.maxFileSizeInBytes
      : STORAGE_DEFAULT_MAX_FILE_SIZE,
    STORAGE_MAX_FILE_SIZE_CEILING,
  );

/**
 * The file step's limit from the project's storage configurations (#305 §6.9, H10). Configurations that
 * cannot be read, or no Default one, leave the import limit; Storage's own refusal then decides.
 */
export const importKeysFileLimit = (
  configurations: readonly IStorageConfiguration[] | null | undefined,
): ImportKeysFileLimit => {
  const configuration = Array.isArray(configurations)
    ? configurations.find((item) => item?.name === IMPORT_STORAGE_CONFIGURATION)
    : undefined;
  if (!configuration) {
    return { maxBytes: IMPORT_KEYS_MAX_FILE_SIZE, storageBytes: null, storageBound: false };
  }
  const storageBytes = storageLimitOf(configuration);
  return {
    maxBytes: Math.min(storageBytes, IMPORT_KEYS_MAX_FILE_SIZE),
    storageBytes,
    storageBound: storageBytes < IMPORT_KEYS_MAX_FILE_SIZE,
  };
};

/** The file step's limit for the current project (#305 H10). */
export const useImportKeysFileLimit = (): ImportKeysFileLimit => {
  const { data, isError } = useGetStorageConfigurations();
  return importKeysFileLimit(isError ? null : data);
};
