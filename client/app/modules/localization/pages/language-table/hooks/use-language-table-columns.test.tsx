import "@/modules/localization/i18n";
import type { ReactNode } from "react";
import { render, renderHook, screen } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import {
  getCompletenessCellValue,
  hasNonEmptyValue,
  isKeyComplete,
  useLanguageTableColumns,
} from "./use-language-table-columns";
import type { IBlocksLanguageKey, ILanguageConfig } from "@/modules/localization/models/language";
import {
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";

const enUS: ILanguageConfig = { languageCode: "en-US", languageName: "English" };
const deDE: ILanguageConfig = { languageCode: "de-DE", languageName: "German" };

const makeResource = (culture: string, value: string): IBlocksLanguageKey["resources"][number] => ({
  culture,
  value,
});

// H1
it("returns Complete when every active language has a non-empty resource", () => {
  const resources: IBlocksLanguageKey["resources"] = [
    makeResource("en-US", "Save"),
    makeResource("de-DE", "Speichern"),
  ];
  expect(getCompletenessCellValue(resources, [enUS, deDE])).toBe("Complete");
});

// H2
it("returns Partial when some active languages have non-empty resources", () => {
  const resources: IBlocksLanguageKey["resources"] = [makeResource("en-US", "Save")];
  expect(getCompletenessCellValue(resources, [enUS, deDE])).toBe("Partial");
});

// H3
it("returns No translation when resources is empty", () => {
  expect(getCompletenessCellValue([], [enUS])).toBe("No translation");
  expect(getCompletenessCellValue([], [])).toBe("No translation");
});

// C1 — BUG FIX: all-empty-string key was "Complete", should be "No translation"
it("returns No translation when all resources are empty strings", () => {
  const resources: IBlocksLanguageKey["resources"] = [
    makeResource("en-US", ""),
    makeResource("de-DE", ""),
  ];
  expect(getCompletenessCellValue(resources, [enUS, deDE])).toBe("No translation");
});

// C2 — BUG FIX: retired-language-only key was "Partial", should be "No translation"
it("returns No translation when all resources belong to retired languages", () => {
  const resources: IBlocksLanguageKey["resources"] = [makeResource("de-DE", "Hallo")];
  expect(getCompletenessCellValue(resources, [enUS])).toBe("No translation");
});

// C3 — BUG FIX: retired-language key with empty value
it("returns No translation for retired-language resource with empty value", () => {
  const resources: IBlocksLanguageKey["resources"] = [makeResource("de-DE", "")];
  expect(getCompletenessCellValue(resources, [enUS])).toBe("No translation");
});

// C4 — hasNonEmptyValue must remain correct for per-cell use
it("hasNonEmptyValue returns false for empty string", () => {
  expect(hasNonEmptyValue(makeResource("en-US", ""))).toBe(false);
});

it("hasNonEmptyValue returns true for non-empty string", () => {
  expect(hasNonEmptyValue(makeResource("en-US", "Save"))).toBe(true);
});

it("hasNonEmptyValue returns false for undefined", () => {
  expect(hasNonEmptyValue(undefined)).toBe(false);
});

// H5
it("treats empty-string resource as missing within active-language completeness check", () => {
  const resources: IBlocksLanguageKey["resources"] = [
    makeResource("en-US", "Save"),
    makeResource("de-DE", ""),
  ];
  // en-US is non-empty, de-DE is empty (treated as missing) → Partial
  expect(getCompletenessCellValue(resources, [enUS, deDE])).toBe("Partial");
});

// H6
it("returns No translation when languageListData is empty or undefined", () => {
  expect(getCompletenessCellValue([makeResource("en-US", "Save")], [])).toBe("No translation");
  expect(getCompletenessCellValue([makeResource("en-US", "Save")], undefined)).toBe(
    "No translation",
  );
});

// H6 / C2 combined — all languages retired
it("returns No translation when resources exist only for languages not in languageListData", () => {
  const resources: IBlocksLanguageKey["resources"] = [
    makeResource("de-DE", "Hallo"),
    makeResource("fr-FR", ""),
  ];
  expect(getCompletenessCellValue(resources, [enUS])).toBe("No translation");
});

// Existing correct behaviour — must not regress
it("returns Partial when some but not all active languages are missing", () => {
  const resources: IBlocksLanguageKey["resources"] = [makeResource("en-US", "Save")];
  expect(getCompletenessCellValue(resources, [enUS, deDE])).toBe("Partial");
});

// isKeyComplete unit tests
it("isKeyComplete returns true when all language codes have non-empty resources", () => {
  const resources = [makeResource("en-US", "Save"), makeResource("de-DE", "Hallo")];
  expect(isKeyComplete(resources, ["en-US", "de-DE"])).toBe(true);
});

it("isKeyComplete returns false when at least one language code is missing a non-empty resource", () => {
  const resources = [makeResource("en-US", "Save")];
  expect(isKeyComplete(resources, ["en-US", "de-DE"])).toBe(false);
});

const renderModuleCell = (
  moduleId: string,
  options: Pick<
    Parameters<typeof useLanguageTableColumns>[0],
    "languageModules" | "isLanguageModulesPending"
  >,
) => {
  const { result } = renderHook(() =>
    useLanguageTableColumns({
      expandedRowId: null,
      onSortChange: vi.fn(),
      onToggleExpanded: vi.fn(),
      selectedLanguages: [],
      selectedOptionalColumns: [],
      sortQueryParams: { sortBy: "LastUpdateDate", isDescending: true } as never,
      translatingKeys: new Set(),
      ...options,
    }),
  );
  const moduleColumn = result.current.find(
    (column) => (column as { accessorKey?: string }).accessorKey === "moduleId",
  )!;
  const cell = moduleColumn.cell as (context: unknown) => ReactNode;
  return render(<>{cell({ row: { getValue: () => moduleId } })}</>);
};

it("module cell shows the module name when the module is known", () => {
  renderModuleCell("m1", { languageModules: [{ itemId: "m1", moduleName: "auth" }] });
  expect(screen.getByText("auth")).toBeTruthy();
});

it("module cell shows Loading… while an imported module is still being fetched", () => {
  renderModuleCell("m1", { languageModules: [], isLanguageModulesPending: true });
  expect(screen.getByText("Loading…")).toBeTruthy();
});

it("module cell stays empty when the module is unknown and nothing is pending", () => {
  const { container } = renderModuleCell("m1", { languageModules: [] });
  expect(container.innerHTML).toBe("");
});

it("module cell renders the module name as a palette-coloured pill", () => {
  renderModuleCell("m1", { languageModules: [{ itemId: "m1", moduleName: "auth" }] });
  const pill = screen.getByText("auth");
  expect(pill.className).toContain("rounded-full");
  expect(pill.className).toContain(
    getModuleBadgeColorClass("m1", buildModuleBadgeColorMap([{ itemId: "m1" }])),
  );
  expect(pill.getAttribute("style")).toBeNull();
});

it("module cells give two different modules two different pill colours", () => {
  const languageModules = [
    { itemId: "m1", moduleName: "auth" },
    { itemId: "m2", moduleName: "billing" },
  ];
  const fill = (name: string) =>
    screen
      .getByText(name)
      .className.split(" ")
      .find((cls) => cls.startsWith("bg-"));
  renderModuleCell("m1", { languageModules });
  renderModuleCell("m2", { languageModules });
  expect(fill("auth")).toBeTruthy();
  expect(fill("auth")).not.toBe(fill("billing"));
});

// SPEC13 issue 28: language cells read in their language's direction.
const arSA: ILanguageConfig = { languageCode: "ar-SA", languageName: "Arabic" };

const renderLanguageCell = (languageCode: string, resources: IBlocksLanguageKey["resources"]) => {
  const { result } = renderHook(() =>
    useLanguageTableColumns({
      expandedRowId: null,
      onSortChange: vi.fn(),
      onToggleExpanded: vi.fn(),
      languageListData: [enUS, deDE, arSA],
      selectedLanguages: [languageCode],
      selectedOptionalColumns: [],
      sortQueryParams: { sortBy: "LastUpdateDate", isDescending: true } as never,
      translatingKeys: new Set(),
    }),
  );
  const languageColumn = result.current.find(
    (column) => (column as { accessorKey?: string }).accessorKey === `resources.${languageCode}`,
  )!;
  const cell = languageColumn.cell as (context: unknown) => ReactNode;
  return render(<>{cell({ row: { original: { itemId: "k1", resources } } })}</>);
};

it("language cell renders an rtl value with dir=rtl and the copy button outside it (H9)", () => {
  renderLanguageCell("ar-SA", [makeResource("ar-SA", "مرحبا")]);
  const value = screen.getByText("مرحبا");
  expect(value).toHaveAttribute("dir", "rtl");
  const copy = screen.getByRole("button");
  expect(copy).not.toHaveAttribute("dir");
  expect(value.contains(copy)).toBe(false);
  expect(copy.closest("[dir]")).toBeNull();
});

it("language cell renders an ltr value with dir=ltr (C9)", () => {
  renderLanguageCell("en-US", [makeResource("en-US", "Save")]);
  expect(screen.getByText("Save")).toHaveAttribute("dir", "ltr");
});

it("empty language cell keeps the _ placeholder without a dir (C11)", () => {
  renderLanguageCell("ar-SA", [makeResource("ar-SA", "")]);
  const placeholder = screen.getByText("_");
  expect(placeholder).not.toHaveAttribute("dir");
  expect(placeholder.closest("[dir]")).toBeNull();
});
