import { lazy, Suspense } from "react";
import { useParams } from "react-router";
import GlossaryTable from "@/modules/localization/components/glossary/glossary-table";
import GlossaryDetails from "@/modules/localization/components/glossary/glossary-details";
import { AddNewLanguageKey } from "@/modules/localization/pages/add-new-language-key/add-new-language-key";
import { Configure } from "@/modules/localization/pages/configure/configure";
import { ExportHistory } from "@/modules/localization/pages/export-history/export-history";
import { KeyDetails } from "@/modules/localization/pages/key-details/key-details";
import { LanguageLogs } from "@/modules/localization/pages/activity-log/language-logs";
import { LanguageTable } from "@/modules/localization/pages/language-table/language-table";
import { ModuleTable } from "@/modules/localization/pages/modules/module-table/module-table";
import { ModuleDetails } from "@/modules/localization/pages/modules/module-details/module-details";
import { ExtensionGuides } from "@/modules/localization/pages/extension-guides/extension-guides";
import { ExportTracker } from "@/modules/localization/components/export-tracker/export-tracker";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";

// The project glossary history loads only when it is first opened, so it adds nothing to the main bundle
// (SPEC41 section 5).
const GlossaryHistoryPage = lazy(
  () => import("@/modules/localization/pages/glossary-history/glossary-history-page"),
);

/**
 * Every Localization route renders through this layout, so the export tracker here follows started exports on
 * any Localization page (SPEC24 D2).
 */
function LocalizationPageLayout({ children }: { children: React.ReactNode }) {
  return (
    <div className="h-full w-full min-w-0 p-6">
      <ExportTracker />
      {children}
    </div>
  );
}

export function LocalizationLanguageHomePage() {
  return (
    <LocalizationPageLayout>
      <LanguageTable />
    </LocalizationPageLayout>
  );
}

export function LocalizationNewKeyPage() {
  return (
    <LocalizationPageLayout>
      <AddNewLanguageKey />
    </LocalizationPageLayout>
  );
}

export function LocalizationKeyDetailPage() {
  return (
    <LocalizationPageLayout>
      <KeyDetails />
    </LocalizationPageLayout>
  );
}

export function LocalizationConfigurePage() {
  return (
    <LocalizationPageLayout>
      <Configure />
    </LocalizationPageLayout>
  );
}

export function LocalizationModulesPage() {
  return (
    <LocalizationPageLayout>
      <ModuleTable />
    </LocalizationPageLayout>
  );
}

export function LocalizationModuleDetailPage() {
  return (
    <LocalizationPageLayout>
      <ModuleDetails />
    </LocalizationPageLayout>
  );
}

export function LocalizationExportHistoryPage() {
  return (
    <LocalizationPageLayout>
      <ExportHistory />
    </LocalizationPageLayout>
  );
}

export function LocalizationLogsPage() {
  return (
    <LocalizationPageLayout>
      <LanguageLogs />
    </LocalizationPageLayout>
  );
}

export function LocalizationGlossaryPage() {
  return (
    <LocalizationPageLayout>
      <GlossaryTable />
    </LocalizationPageLayout>
  );
}

export function LocalizationGlossaryHistoryPage() {
  return (
    <LocalizationPageLayout>
      <Suspense fallback={<Skeleton className="h-8 w-48" />}>
        <GlossaryHistoryPage />
      </Suspense>
    </LocalizationPageLayout>
  );
}

export function LocalizationGlossaryDetailPage() {
  const { glossaryId } = useParams<{ glossaryId: string }>();
  return (
    <LocalizationPageLayout>
      <GlossaryDetails itemId={glossaryId ?? ""} />
    </LocalizationPageLayout>
  );
}

export function LocalizationExtensionGuidesPage() {
  return (
    <LocalizationPageLayout>
      <ExtensionGuides />
    </LocalizationPageLayout>
  );
}
