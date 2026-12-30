import type { IStorageConfiguration } from "@/modules/data/storage/models/storage.model";
import { getStorageProvider } from "@/modules/data/storage/utils/storage-provider";

export type StorageFilterValues = {
  search: string;
  /** Provider keys of the storage-provider helper (`aws`, `azure`, `sftp`, `s3compatible`). */
  providers: string[];
  types: string[];
};

const normalizeValue = (value: string | null | undefined): string =>
  (value ?? "").trim().toLowerCase();

export const filterStorageConfigurations = (
  configurations: IStorageConfiguration[],
  filters: StorageFilterValues,
): IStorageConfiguration[] => {
  const normalizedSearch = normalizeValue(filters.search);

  return configurations.filter((configuration) => {
    const provider = getStorageProvider(configuration.storageStrategy);

    // The name and the label shown on the card; the raw stored value is not searched.
    const matchesSearch =
      normalizedSearch.length === 0 ||
      [configuration.name, provider.label].some((value) =>
        normalizeValue(value).includes(normalizedSearch),
      );

    // "AWS" covers both AWS and legacy Amazon; an Other configuration shows only unfiltered.
    const matchesProvider =
      filters.providers.length === 0 ||
      (!provider.isOther && filters.providers.includes(provider.key));

    return matchesSearch && matchesProvider;
  });
};
