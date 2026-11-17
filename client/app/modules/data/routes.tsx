import type { RouteObject } from "react-router";
import { DataPageFallback } from "./components/page-fallback";

type Page = { default: React.ComponentType };

/**
 * Each page is its own chunk: the console's main bundle does not carry the data module (data-gateway, storage, the
 * playground editors). The module's i18n namespaces are registered before its first page renders. A deep link (the
 * first load lands on a data page) shows DataPageFallback inside the shell while the chunk loads, not a blank page.
 */
const page = (load: () => Promise<Page>): Pick<RouteObject, "lazy" | "HydrateFallback"> => ({
  HydrateFallback: DataPageFallback,
  lazy: async () => {
    await import("./i18n");
    const { default: Component } = await load();
    return { Component };
  },
});

/**
 * The data area's console routes (the old data console's routed pages: data-gateway and storage). Relative paths: the
 * router spreads them under the environment route, so `/app/:itemId/data-gateway`,
 * `/app/:itemId/storage/trash`, and so on (the URLs the old data console had).
 */
export const routes: RouteObject[] = [
  { path: "data-gateway", ...page(() => import("./pages/data-gateway-schemas")) },
  { path: "data-gateway/security", ...page(() => import("./pages/data-gateway-security")) },
  { path: "data-gateway/playground", ...page(() => import("./pages/data-gateway-playground")) },
  { path: "data-gateway/logs", ...page(() => import("./pages/data-gateway-logs")) },
  { path: "data-gateway/analytics", ...page(() => import("./pages/data-gateway-analytics")) },
  { path: "data-gateway/configuration", ...page(() => import("./pages/data-gateway-configuration")) },
  { path: "storage", ...page(() => import("./pages/storage-page")) },
  { path: "storage/search", ...page(() => import("./pages/storage-search-page")) },
  { path: "storage/trash", ...page(() => import("./pages/storage-trash-page")) },
];
