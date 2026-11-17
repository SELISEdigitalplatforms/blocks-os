import { Navigate, type RouteObject } from "react-router";
import "./i18n";
import DataGatewayAnalyticsPage from "./pages/data-gateway-analytics";
import DataGatewayConfigurationPage from "./pages/data-gateway-configuration";
import DataGatewayLogsPage from "./pages/data-gateway-logs";
import DataGatewayPlaygroundPage from "./pages/data-gateway-playground";
import DataGatewaySchemasPage from "./pages/data-gateway-schemas";
import DataGatewaySecurityPage from "./pages/data-gateway-security";
import StoragePage from "./pages/storage-page";
import StorageSearchPage from "./pages/storage-search-page";
import StorageTrashPage from "./pages/storage-trash-page";

/**
 * The data area's console routes (the old data console's routed pages: data-gateway and storage). Relative paths: the
 * router mounts them under the environment route at `data/*`, so `/app/:itemId/data/data-gateway`,
 * `/app/:itemId/data/storage/trash`, and so on.
 */
export const routes: RouteObject[] = [
  { index: true, element: <Navigate to="data-gateway" replace /> },
  { path: "data-gateway", element: <DataGatewaySchemasPage /> },
  { path: "data-gateway/security", element: <DataGatewaySecurityPage /> },
  { path: "data-gateway/playground", element: <DataGatewayPlaygroundPage /> },
  { path: "data-gateway/logs", element: <DataGatewayLogsPage /> },
  { path: "data-gateway/analytics", element: <DataGatewayAnalyticsPage /> },
  { path: "data-gateway/configuration", element: <DataGatewayConfigurationPage /> },
  { path: "storage", element: <StoragePage /> },
  { path: "storage/search", element: <StorageSearchPage /> },
  { path: "storage/trash", element: <StorageTrashPage /> },
];
