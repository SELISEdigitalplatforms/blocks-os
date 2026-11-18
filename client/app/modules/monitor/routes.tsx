import { DashboardOverview } from "@seliseblocks/genesis-os/pages";
import { Navigate, type RouteObject } from "react-router";
import "./i18n";
import { MonitorLayout } from "./layouts/monitor-layout";
import AlertRecipientsPage from "./pages/alert-recipients";
import IncidentPage from "./pages/incidents";
import MonitorPage from "./pages/monitor";
import MonitorDetailsPage from "./pages/monitor/details";
import ReposPage from "./pages/repos";
import RepoDetailsPage from "./pages/repos/details";

/**
 * The monitor area's console routes (the old monitor console's routed pages). Relative paths: the
 * router mounts them under the environment route at `monitor/*`, so `/app/:itemId/monitor/dashboard`,
 * `/app/:itemId/monitor/monitor/:id`, and so on; the sub-paths are the old console's.
 *
 * Why not spread them straight under `/app/:itemId/` like other modules: `dashboard` collides with
 * os's `/app/:itemId/dashboard`, so monitor keeps its `monitor/` segment; its links use useMonitorPath.
 * (Its index route would also duplicate os's; no other path collides. routes.test.tsx checks both.)
 *
 * The old console had two index routes for `/app/:itemId`: one to `dashboard` and, unreachable behind
 * it, one inside the layout to `monitor`. Only the one that matched is kept.
 */
export const routes: RouteObject[] = [
  { index: true, element: <Navigate to="dashboard" replace /> },
  { path: "dashboard", element: <DashboardOverview /> },
  {
    element: <MonitorLayout />,
    children: [
      { path: "monitor", element: <MonitorPage /> },
      { path: "monitor/:id", element: <MonitorDetailsPage /> },
      { path: "monitor/incidents/:id", element: <IncidentPage /> },
      { path: "alert-recipients", element: <AlertRecipientsPage /> },
      { path: "repos", element: <ReposPage /> },
      { path: "repo/:repoId", element: <RepoDetailsPage /> },
      { path: "repos/:repoId", element: <RepoDetailsPage /> },
    ],
  },
];
