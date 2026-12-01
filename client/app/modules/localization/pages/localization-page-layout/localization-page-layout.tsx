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

function LocalizationPageLayout({
  children,
  frosted = false,
}: {
  children: React.ReactNode;
  /** Paints the watercolor wall behind the page, for pages whose cards are frosted glass. */
  frosted?: boolean;
}) {
  if (!frosted) return <div className="h-full w-full min-w-0 p-6">{children}</div>;
  return (
    <div className="frost-backdrop min-h-full w-full min-w-0 px-4 pb-14 pt-6 sm:px-7 sm:pt-8">
      <div className="mx-auto w-full max-w-[1520px]">{children}</div>
    </div>
  );
}

export function LocalizationLanguageHomePage() {
  return (
    <LocalizationPageLayout frosted>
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
