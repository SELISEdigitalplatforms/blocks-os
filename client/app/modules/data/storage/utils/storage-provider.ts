import { tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_STORAGE_MODULE = "data.storage";

/** The providers the Data › Storage screens tell apart; every unknown stored value is "other". */
export type StorageProviderKey = "aws" | "azure" | "s3compatible" | "sftp" | "other";

/** Which icon the provider tile shows. */
export type StorageProviderIcon = "amazon" | "azure" | "sftp" | "other";

export interface StorageProvider {
  key: StorageProviderKey;
  label: string;
  icon: StorageProviderIcon;
  /** Tailwind classes of the provider tile, light and dark. */
  colorClass: string;
  /** The stored `storageStrategy` as given ("" for null or undefined). */
  rawValue: string;
  isOther: boolean;
}

type ProviderEntry = Pick<StorageProvider, "icon" | "colorClass"> & { labelKey: string };

const PROVIDERS: Record<StorageProviderKey, ProviderEntry> = {
  aws: {
    labelKey: "STORAGE_PROVIDER.AWS",
    icon: "amazon",
    colorClass: "bg-orange-100 text-orange-600 dark:bg-orange-900/20 dark:text-orange-400",
  },
  azure: {
    labelKey: "STORAGE_PROVIDER.AZURE",
    icon: "azure",
    colorClass: "bg-blue-100 text-blue-600 dark:bg-blue-900/20 dark:text-blue-400",
  },
  s3compatible: {
    labelKey: "STORAGE_PROVIDER.AWS_S3_COMPATIBLE",
    icon: "amazon",
    colorClass: "bg-purple-100 text-purple-600 dark:bg-purple-900/20 dark:text-purple-400",
  },
  sftp: {
    labelKey: "STORAGE_PROVIDER.SFTP",
    icon: "sftp",
    colorClass: "bg-green-100 text-green-600 dark:bg-green-900/20 dark:text-green-400",
  },
  other: {
    labelKey: "STORAGE_PROVIDER.OTHER",
    icon: "other",
    colorClass: "bg-muted text-muted-foreground",
  },
};

/**
 * Stored values, matched exactly (case-sensitive). `Amazon` is the legacy name of `AWS`. A Map, so a
 * value such as "constructor" cannot resolve through the object prototype.
 */
const STORED_VALUE_TO_KEY: ReadonlyMap<string, StorageProviderKey> = new Map([
  ["AWS", "aws"],
  ["Amazon", "aws"],
  ["Azure", "azure"],
  ["S3Compatible", "s3compatible"],
  ["SftpStorage", "sftp"],
]);

/** The Provider filter's options, in display order. There is no option for "other". */
export const STORAGE_PROVIDER_FILTER_KEYS: readonly StorageProviderKey[] = [
  "aws",
  "azure",
  "sftp",
  "s3compatible",
];

export const getStorageProviderLabel = (key: StorageProviderKey): string =>
  tStatic(DATA_STORAGE_MODULE, PROVIDERS[key].labelKey);

/** Label, icon and colour of a stored `storageStrategy`. Unknown values are "Other", never "SFTP". */
export const getStorageProvider = (value: string | null | undefined): StorageProvider => {
  const rawValue = typeof value === "string" ? value : "";
  const key = STORED_VALUE_TO_KEY.get(rawValue) ?? "other";
  const { icon, colorClass } = PROVIDERS[key];
  return {
    key,
    label: getStorageProviderLabel(key),
    icon,
    colorClass,
    rawValue,
    isOther: key === "other",
  };
};

/**
 * The text that names a configuration on screen: its name, or the provider label when the name is
 * empty or only whitespace. For display only; requests send the raw `name`.
 */
export const getStorageDisplayName = (configuration: {
  name?: string | null;
  storageStrategy?: string | null;
}): string =>
  configuration.name?.trim()
    ? configuration.name
    : getStorageProvider(configuration.storageStrategy).label;
