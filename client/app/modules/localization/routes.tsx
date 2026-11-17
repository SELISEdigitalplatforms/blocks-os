import type { RouteObject } from "react-router";
import "./i18n";
import {
  LocalizationConfigurePage,
  LocalizationExtensionGuidesPage,
  LocalizationExportHistoryPage,
  LocalizationGlossaryDetailPage,
  LocalizationGlossaryPage,
  LocalizationKeyDetailPage,
  LocalizationLanguageHomePage,
  LocalizationLogsPage,
  LocalizationModuleDetailPage,
  LocalizationModulesPage,
  LocalizationNewKeyPage,
  LocalizationWordPressPluginGuidePage,
} from "./pages/localization-page-layout/localization-page-layout";

/**
 * The localization console routes, mounted under `/app/:itemId` by `app/router.tsx`. Same paths as the old
 * localization console, so bookmarks keep working. Calls go to `api.localization` (`/api/localization/...`).
 */
export const routes: RouteObject[] = [
  { path: "services/language", element: <LocalizationLanguageHomePage /> },
  { path: "services/configure", element: <LocalizationConfigurePage /> },
  { path: "services/extension-guides", element: <LocalizationExtensionGuidesPage /> },
  { path: "services/wordpress-plugin-guide", element: <LocalizationWordPressPluginGuidePage /> },
  { path: "services/modules", element: <LocalizationModulesPage /> },
  { path: "services/modules/:moduleId", element: <LocalizationModuleDetailPage /> },
  { path: "services/language/export-history", element: <LocalizationExportHistoryPage /> },
  { path: "services/language/logs", element: <LocalizationLogsPage /> },
  { path: "services/language/translations/new-key", element: <LocalizationNewKeyPage /> },
  { path: "services/language/translations/:keyId", element: <LocalizationKeyDetailPage /> },
  { path: "services/glossary", element: <LocalizationGlossaryPage /> },
  { path: "services/glossary/:glossaryId", element: <LocalizationGlossaryDetailPage /> },
];
