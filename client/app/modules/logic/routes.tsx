import { Navigate, type RouteObject } from "react-router";
import { LogicPageFallback } from "./components/page-fallback";
import { LogicRouteError } from "./components/route-error";
import { trackEditorChunk } from "./function-app/utils/editor-chunk";

type Page = { default: React.ComponentType };

/**
 * Each page is its own chunk: the console's main bundle does not carry the logic module, and `@xyflow/react` (the workflow
 * editor) and Monaco (the code editors) load only when a logic page that uses them opens. The module's i18n namespaces are
 * registered, and its stylesheet (the canvas' base styles) loaded, before its first page renders; Monaco's setup (`@/lib/monaco-bundled`) too, on the pages with a code editor. A deep link (the first load lands on a logic page) shows LogicPageFallback
 * inside the shell while the chunk loads, not a blank page.
 */
const page = (
  load: () => Promise<Page>,
  { monaco = false, early }: { monaco?: boolean | "parallel"; early?: () => Promise<void> } = {},
): Pick<RouteObject, "lazy" | "HydrateFallback" | "errorElement"> => ({
  HydrateFallback: LogicPageFallback,
  errorElement: <LogicRouteError />,
  lazy: async () => {
    // The page's own requests start first, then every chunk loads at the same time (not one after the other).
    const started = early?.().catch(() => undefined);
    // The pages with a code editor (or a diff view) set Monaco up first, so `@monaco-editor/react` never falls back to the CDN.
    // "parallel": the page renders (with a skeleton) without waiting and follows the chunk's state (`trackEditorChunk`).
    const setup = monaco ? import("@/lib/monaco-bundled") : null;
    if (monaco === "parallel" && setup) trackEditorChunk(setup);
    const [{ default: Component }] = await Promise.all([
      load(),
      import("./i18n"),
      import("./styles/logic.css"),
      monaco === true ? setup : null,
      started,
    ]);
    return { Component };
  },
});

/**
 * The logic area's console routes (the old logic console's routed pages). Relative paths: the router spreads them under
 * the environment route, so `/app/:itemId/workflow`, `/app/:itemId/schedule/new`, and so on (the URLs the old logic
 * console had). None of them collides with os, data, localization or monitor (routes.test.tsx checks it).
 *
 * The old console also routed `profile` under the environment; os's own `/app/profile` is the one profile page here
 * (`profile` redirects there).
 */
export const routes: RouteObject[] = [
  { path: "workflow/:id", ...page(() => import("./pages/workflow-details/workflow-details-page"), { monaco: true }) },
  { path: "workflow", ...page(() => import("./pages/workflows/workflows-page")) },
  { path: "schedule", ...page(() => import("./pages/schedules/schedules-page")) },
  { path: "schedule/new", ...page(() => import("./pages/schedules/schedule-create-page"), { monaco: true }) },
  { path: "schedule/:scheduleId/edit", ...page(() => import("./pages/schedules/schedule-edit-page"), { monaco: true }) },
  { path: "schedule/:scheduleId", ...page(() => import("./pages/schedules/schedule-details-page"), { monaco: true }) },
  {
    path: "functions",
    ...page(() => import("./pages/functions/functions-page"), { monaco: "parallel", early: () => import("./function-app/prefetch").then((module) => module.prefetchFunctionsPage()) }),
  },
  { path: "functions/:functionId", ...page(() => import("./pages/functions/function-details-page"), { monaco: true }) },
  // Function App pages. The `-` segment is never a function id, so `functions/:functionId` cannot shadow them.
  // Pages the workbench replaced: old links land on the Functions page.
  { path: "functions/-/middleware", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/middleware/:name", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/packages", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/history", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/history/:commitId", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/merge", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/playground", ...page(() => import("./pages/function-app/playground-route-page")) },
  { path: "functions/-/dashboard", ...page(() => import("./pages/function-app/dashboard-route-page")) },
  { path: "functions/-/deploys", element: <Navigate to="../functions" replace /> },
  { path: "functions/-/deploys/:deployId", element: <Navigate to="../functions" replace /> },
  { path: "proxy", ...page(() => import("./pages/proxy/proxies-page"), { monaco: true }) },
  { path: "proxy/new", ...page(() => import("./pages/proxy/proxy-create-page")) },
  { path: "proxy/:proxyId/edit", ...page(() => import("./pages/proxy/proxy-edit-page")) },
  { path: "proxy/:proxyId", ...page(() => import("./pages/proxy/proxy-details-page")) },
  // Old bookmarks: the console's `open-in-os/actions` page (now a plain link to os's Actions page) and `:itemId/profile`.
  { path: "open-in-os/actions", element: <Navigate to="../secret-management/actions" replace /> },
  { path: "profile", element: <Navigate to="/app/profile" replace /> },
];
