import "@/modules/localization/i18n";
import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { describe, expect, it, vi } from "vitest";

import * as pages from "./localization-page-layout";

// Stub the heavy page components so we only exercise the layout wrappers.
vi.mock("@/modules/localization/components/export-tracker/export-tracker", () => ({
  ExportTracker: () => <div data-testid="export-tracker" />,
}));
vi.mock("@/modules/localization/components/glossary/glossary-table", () => ({
  default: () => <div>GlossaryTable</div>,
}));
vi.mock("@/modules/localization/components/glossary/glossary-details", () => ({
  default: ({ itemId }: { itemId: string }) => <div>GlossaryDetails:{itemId}</div>,
}));
vi.mock("@/modules/localization/pages/add-new-language-key/add-new-language-key", () => ({
  AddNewLanguageKey: () => <div>AddNewLanguageKey</div>,
}));
vi.mock("@/modules/localization/pages/configure/configure", () => ({
  Configure: () => <div>Configure</div>,
}));
vi.mock("@/modules/localization/pages/export-history/export-history", () => ({
  ExportHistory: () => <div>ExportHistory</div>,
}));
vi.mock("@/modules/localization/pages/key-details/key-details", () => ({
  KeyDetails: () => <div>KeyDetails</div>,
}));
vi.mock("@/modules/localization/pages/activity-log/language-logs", () => ({
  LanguageLogs: () => <div>LanguageLogs</div>,
}));
vi.mock("@/modules/localization/pages/language-table/language-table", () => ({
  LanguageTable: () => <div>LanguageTable</div>,
}));
vi.mock("@/modules/localization/pages/modules/module-table/module-table", () => ({
  ModuleTable: () => <div>ModuleTable</div>,
}));
vi.mock("@/modules/localization/pages/modules/module-details/module-details", () => ({
  ModuleDetails: () => <div>ModuleDetails</div>,
}));

describe("layout/localization-page-layout", () => {
  it.each([
    ["LocalizationLanguageHomePage", "LanguageTable"],
    ["LocalizationNewKeyPage", "AddNewLanguageKey"],
    ["LocalizationKeyDetailPage", "KeyDetails"],
    ["LocalizationConfigurePage", "Configure"],
    ["LocalizationModulesPage", "ModuleTable"],
    ["LocalizationModuleDetailPage", "ModuleDetails"],
    ["LocalizationExportHistoryPage", "ExportHistory"],
    ["LocalizationLogsPage", "LanguageLogs"],
    ["LocalizationGlossaryPage", "GlossaryTable"],
  ])("%s should render its page content", (pageName, expected) => {
    const Page = (pages as Record<string, React.FC>)[pageName];
    render(<Page />);
    expect(screen.getByText(expected)).toBeTruthy();
    // SPEC24 H7: every Localization page carries the export tracker.
    expect(screen.getAllByTestId("export-tracker")).toHaveLength(1);
  });

  it("LocalizationGlossaryDetailPage should pass the glossaryId from the route", () => {
    render(
      <MemoryRouter initialEntries={["/glossary/g1"]}>
        <Routes>
          <Route path="/glossary/:glossaryId" element={<pages.LocalizationGlossaryDetailPage />} />
        </Routes>
      </MemoryRouter>,
    );
    expect(screen.getByText("GlossaryDetails:g1")).toBeTruthy();
    expect(screen.getByTestId("export-tracker")).toBeTruthy();
  });
});
