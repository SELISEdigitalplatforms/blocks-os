import { http } from "@/modules/data/lib/http";
import {
  IStorageConfiguration,
} from "@/modules/data/storage/models/storage.model";
import { STORAGE_CONFIG_ENDPOINTS } from "@/modules/data/storage/constants/endpoint.constant";
import { normalizeStorageConfigurationsList } from "@/modules/data/storage/utils/normalize-storage-configurations-list";

/** Read-only: storage configurations are created, saved and deleted in Blocks OS. */
export class StorageConfiguration {
  async gets(projectKey: string): Promise<IStorageConfiguration[]> {
    const raw = await http.get<unknown>(
      `${STORAGE_CONFIG_ENDPOINTS.GET_CONFIGS}?ProjectKey=${projectKey}`,
      undefined,
      { absoluteUrl: true },
    );
    return normalizeStorageConfigurationsList(raw);
  }
}
