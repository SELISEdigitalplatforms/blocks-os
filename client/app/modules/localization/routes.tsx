import type { RouteObject } from "react-router";
import "./i18n";
import {
  LocalizationConfigurePage,
  LocalizationExtensionGuidesPage,
  LocalizationExportHistoryPage,
  LocalizationGlossaryDetailPage,
  LocalizationGlossaryHistoryPage,
  LocalizationGlossaryPage,
  LocalizationKeyDetailPage,
  LocalizationLanguageHomePage,
  LocalizationLogsPage,
  LocalizationModuleDetailPage,
  LocalizationModulesPage,
  LocalizationNewKeyPage,
} from "./pages/localization-page-layout/localization-page-layout";

/**
 * The localization console routes, mounted under `/app/:itemId` by `app/router.tsx`. Same paths as the old
 * localization console, so bookmarks keep working. Calls go to `api.localization` (`/api/localization/...`).
 */
export const routes: RouteObject[] = [
  { path: "services/language", element: <LocalizationLanguageHomePage /> },
  { path: "services/configure", element: <LocalizationConfigurePage /> },
  { path: "services/extension-guides", element: <LocalizationExtensionGuidesPage /> },
  { path: "services/modules", element: <LocalizationModulesPage /> },
  { path: "services/modules/:moduleId", element: <LocalizationModuleDetailPage /> },
  { path: "services/language/export-history", element: <LocalizationExportHistoryPage /> },
  { path: "services/language/logs", element: <LocalizationLogsPage /> },
  { path: "services/language/translations/new-key", element: <LocalizationNewKeyPage /> },
  { path: "services/language/translations/:keyId", element: <LocalizationKeyDetailPage /> },
  { path: "services/glossary", element: <LocalizationGlossaryPage /> },
  // Before `:glossaryId`, so `history` is never read as a glossary id (SPEC41 C14).
  { path: "services/glossary/history", element: <LocalizationGlossaryHistoryPage /> },
  { path: "services/glossary/:glossaryId", element: <LocalizationGlossaryDetailPage /> },
];
