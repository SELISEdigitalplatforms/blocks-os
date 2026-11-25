import { useQuery } from "@tanstack/react-query";
import type { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { configurationService } from "@/modules/data/data-gateway/services/configuration.service";

/** Page size of the export picker's list requests, as the other schema pickers use. */
export const EXPORT_SCHEMA_LIST_PAGE_SIZE = 200;

/**
 * Every non-system schema of the project, read page by page (sorted by name, so pages are stable) until
 * `totalCount` items are in. Requests are sequential: ⌈totalCount / 200⌉ of them.
 */
export async function fetchAllExportSchemas(projectKey: string): Promise<ISchemaDetails[]> {
  const byId = new Map<string, ISchemaDetails>();
  let total = Number.POSITIVE_INFINITY;
  // Counts unique schemas: a schema created while paging can shift a duplicate onto the next page.
  for (let pageNo = 1; byId.size < total; pageNo++) {
    // Sequential on purpose: each page waits for the previous one (spec §5).
    const response = await configurationService.getSchemaList({
      projectKey,
      keyword: "",
      pageNo,
      pageSize: EXPORT_SCHEMA_LIST_PAGE_SIZE,
      sortBy: "SchemaName",
      sortDescending: false,
      schemaType: "",
    });
    const totalCount = response?.data?.totalCount;
    if (response?.isSuccess === false || typeof totalCount !== "number") {
      // Internal only: the picker shows its own inline error text with Retry.
      throw new Error("schema list request failed");
    }
    const items = response.data.items ?? [];
    total = totalCount;
    for (const item of items) byId.set(item.id, item);
    // A short page means the list shrank while paging; stop instead of asking for empty pages.
    if (items.length < EXPORT_SCHEMA_LIST_PAGE_SIZE) break;
  }
  return [...byId.values()];
}

/**
 * The export picker's schema list. Loaded only while `enabled` (Selected schemas is chosen), once per
 * modal session: `sessionId` changes each time the modal opens.
 */
export function useExportSchemaList(projectKey: string, sessionId: number, enabled: boolean) {
  return useQuery({
    queryKey: ["export-schema-picker", projectKey, sessionId],
    queryFn: () => fetchAllExportSchemas(projectKey),
    enabled: enabled && projectKey !== "",
    staleTime: Number.POSITIVE_INFINITY,
    // Step 1 unmounts on steps 2 and 3; keep the list for Back within a long session.
    gcTime: 30 * 60 * 1000,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    retry: false,
  });
}
