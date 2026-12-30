import { useLocation } from "react-router";
import { useT } from "@seliseblocks/genesis-os/i18n";
import PageBreadcrumb, { type BreadcrumbTitles } from "@/components/breadcrumb/breadcrumb";

/**
 * The localization pages live under `/app/:itemId/services/...` (merged into os). The shared breadcrumb looks up
 * titles by the href with the `:itemId` segment removed (`/app/services/...`), so the titles below are keyed that way.
 * `null` hides a crumb that has no page of its own (`services`, `translations`).
 */
const getSectionTitles = (t: (key: string) => string): BreadcrumbTitles => ({
  "/app/services": null,
  "/app/services/language": t("NAVIGATION.TRANSLATIONS"),
  "/app/services/language/translations": null,
  "/app/services/language/export-history": t("BREADCRUMB.EXPORT_HISTORY"),
  "/app/services/modules": t("NAVIGATION.MODULES"),
  "/app/services/glossary": t("NAVIGATION.GLOSSARY"),
  "/app/services/glossary/history": t("BREADCRUMB.GLOSSARY_HISTORY"),
  "/app/services/configure": t("NAVIGATION.CONFIGURATION"),
});

/**
 * Breadcrumb of the localization pages: starts at the service section (the `App` and project id crumbs are left out,
 * as on the other merged services) and names the current page `currentTitle` when given (a key, module or glossary
 * name).
 */
export function LocalizationBreadcrumb({ currentTitle }: Readonly<{ currentTitle?: string }>) {
  const { t } = useT("localization.shared");
  const { pathname } = useLocation();
  const currentPath = pathname.replace(/\/+$/, "");

  const customTitles: BreadcrumbTitles = {
    ...getSectionTitles(t),
    ...(currentTitle ? { [currentPath]: currentTitle } : {}),
  };

  return <PageBreadcrumb breadcrumbIndex={3} customTitles={customTitles} />;
}
