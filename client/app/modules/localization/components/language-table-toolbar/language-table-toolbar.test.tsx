import { fireEvent, renderHook, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createElement, type ReactNode } from "react";
import { NuqsTestingAdapter } from "nuqs/adapters/testing";
import { describe, expect, it } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import {
  LanguageTableToolbar,
  shouldShowGlossaryIssuesFilter,
  useKeysFilterQueryParams,
  useKeysSortQueryParams,
} from "./language-table-toolbar";

const nuqsWrapper = ({ children }: { children: ReactNode }) =>
  createElement(NuqsTestingAdapter, { searchParams: "" }, children);

describe("components/language-table-toolbar", () => {
  it("useKeysFilterQueryParams should default all params", () => {
    const { result } = renderHook(() => useKeysFilterQueryParams(), {
      wrapper: nuqsWrapper,
    });
    expect(result.current.queryParams).toMatchObject({
      pageNumber: 0,
      pageSize: 10,
      search: "",
      moduleIds: [],
      missingLanguages: [],
    });
  });

  it("useKeysSortQueryParams should default to KeyName ascending", () => {
    const { result } = renderHook(() => useKeysSortQueryParams(), {
      wrapper: nuqsWrapper,
    });
    expect(result.current.sortQueryParams).toEqual({
      property: "KeyName",
      isDescending: false,
    });
  });

  it("should render module and missing-translation filters", () => {
    renderWithProviders(
      <LanguageTableToolbar
        languageModulesData={[{ itemId: "m1", moduleName: "UILM" }]}
        languagesData={[{ languageCode: "en-US", languageName: "English" }]}
      />,
    );
    expect(screen.getAllByText("Modules").length).toBeGreaterThan(0);
    expect(screen.getAllByText("Missing Translations").length).toBeGreaterThan(0);
  });

  it("should open the module filter and toggle a value", () => {
    renderWithProviders(
      <LanguageTableToolbar
        languageModulesData={[{ itemId: "m1", moduleName: "UILM" }]}
        languagesData={[]}
      />,
    );
    fireEvent.click(screen.getAllByText("Modules")[0]);
    fireEvent.click(screen.getByRole("option", { name: "UILM" }));
    // Reset appears once a filter differs from defaults.
    expect(screen.getAllByText("Reset").length).toBeGreaterThan(0);
  });

  it("should disable its filter controls when the table has no keys", () => {
    const { container } = renderWithProviders(
      <LanguageTableToolbar languageModulesData={[]} languagesData={[]} disabled />,
    );

    expect((container.querySelector("fieldset") as HTMLFieldSetElement).disabled).toBe(true);
    fireEvent.click(screen.getAllByText("Modules")[0]);
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  describe("Glossary issues filter", () => {
    const Probe = () => {
      const { queryParams } = useKeysFilterQueryParams();
      return <pre data-testid="params">{JSON.stringify(queryParams)}</pre>;
    };
    const params = () => JSON.parse(screen.getByTestId("params").textContent || "{}");
    const toolbar = (glossaryIssueCount?: number, disabled = false) => (
      <>
        <LanguageTableToolbar
          languageModulesData={[{ itemId: "m1", moduleName: "UILM" }]}
          languagesData={[]}
          glossaryIssueCount={glossaryIssueCount}
          disabled={disabled}
        />
        <Probe />
      </>
    );
    const renderToolbar = (searchParams = "", glossaryIssueCount?: number, disabled = false) =>
      renderWithProviders(toolbar(glossaryIssueCount, disabled), { searchParams });
    // The desktop row renders the filter; the mobile sheet renders it again only while open.
    const glossaryButtons = () => screen.queryAllByRole("button", { name: /Glossary issues/ });
    const glossaryButton = () => glossaryButtons()[0];
    const desktopRow = (container: HTMLElement) =>
      container.querySelector(".md\\:flex") as HTMLElement;
    const openMobileSheet = (container: HTMLElement) => {
      const trigger = container.querySelector(".md\\:hidden > button") as HTMLButtonElement;
      fireEvent.click(trigger);
      return screen.getByRole("dialog");
    };
    const desktopLabels = (container: HTMLElement) =>
      Array.from(desktopRow(container).querySelectorAll("button")).map((button) =>
        button.textContent?.trim(),
      );

    describe("shouldShowGlossaryIssuesFilter (§4 visibility table)", () => {
      it.each([
        [false, undefined, false],
        [false, 0, false],
        [false, 3, true],
        [true, undefined, true],
        [true, 0, true],
        [true, 3, true],
        [false, -1, false],
        [false, Number.NaN, false],
        [false, Number.POSITIVE_INFINITY, false],
      ])("filter on=%s, count=%s -> shown=%s", (isOn, count, shown) => {
        expect(shouldShowGlossaryIssuesFilter(isOn, count)).toBe(shown);
      });
    });

    it("shows the chip, not pressed, with a warning badge when the count is above 0 (H1, C10, C11)", () => {
      renderToolbar("", 7);
      expect(glossaryButtons()).toHaveLength(1);
      const button = glossaryButton();
      expect(button.getAttribute("aria-pressed")).toBe("false");
      expect(button.textContent).toBe("Glossary issues7");
      expect(button.className).toContain("border-dashed");
      const countBadge = screen.getAllByText("7")[0];
      expect(countBadge.classList.contains("bg-warning-100")).toBe(true);
      expect(countBadge.classList.contains("text-warning-700")).toBe(true);
    });

    it("leaves the chip out of the desktop row when the count is 0, keeping the other four in order (H2, H4, C7)", () => {
      const { container } = renderToolbar("", 0);
      expect(glossaryButtons()).toHaveLength(0);
      // MultiSelect renders a full and a short label, so each text contains its filter's label.
      const labels = desktopLabels(container);
      expect(labels).toHaveLength(4);
      ["Modules", "Missing Translations", "Create Date", "Last Update Date"].forEach((label, i) =>
        expect(labels[i]).toContain(label),
      );
      expect(screen.queryByText("Reset")).toBeNull();
    });

    it("leaves the chip out of the mobile filter sheet when the count is 0 (H3)", () => {
      const { container } = renderToolbar("", 0);
      const sheet = openMobileSheet(container);
      expect(within(sheet).queryByRole("button", { name: /Glossary issues/ })).toBeNull();
      expect(within(sheet).getByText("Missing Translations")).toBeTruthy();
    });

    it("shows the chip in the mobile filter sheet when the count is above 0", () => {
      const { container } = renderToolbar("", 2);
      const sheet = openMobileSheet(container);
      expect(within(sheet).getByRole("button", { name: /Glossary issues/ })).toBeTruthy();
    });

    it("hides the chip while the count is unknown and the filter is off (C1, C2, C4)", () => {
      renderToolbar("", undefined);
      expect(glossaryButtons()).toHaveLength(0);
    });

    it("keeps an active filter visible and pressed: no badge while the count is unknown (C3)", () => {
      renderToolbar("?glossaryIssues=true", undefined);
      expect(glossaryButton().getAttribute("aria-pressed")).toBe("true");
      expect(glossaryButton().textContent).toBe("Glossary issues");
    });

    it("keeps an active filter visible and pressed with badge 0 (H8)", () => {
      renderToolbar("?glossaryIssues=true", 0);
      expect(glossaryButton().getAttribute("aria-pressed")).toBe("true");
      expect(glossaryButton().textContent).toBe("Glossary issues0");
    });

    it("removes and brings back the chip as the count changes, keeping the other filters (H5, H6)", () => {
      const { rerender } = renderToolbar("?moduleIds=m1", 3);
      expect(glossaryButtons()).toHaveLength(1);

      rerender(toolbar(0));
      expect(glossaryButtons()).toHaveLength(0);
      expect(params()).toMatchObject({ moduleIds: ["m1"], glossaryIssues: false });

      rerender(toolbar(5));
      expect(glossaryButton().textContent).toBe("Glossary issues5");
    });

    it("toggles like the other filter buttons and returns to the first page (H7)", () => {
      renderToolbar("?pageNumber=4", 3);

      expect(glossaryButton().getAttribute("aria-pressed")).toBe("false");
      expect(screen.queryByText("Reset")).toBeNull();

      fireEvent.click(glossaryButton());
      expect(params()).toMatchObject({ glossaryIssues: true, pageNumber: 0 });
      expect(glossaryButton().getAttribute("aria-pressed")).toBe("true");
      expect(screen.getAllByText("Reset").length).toBeGreaterThan(0);

      fireEvent.click(glossaryButton());
      expect(params()).toMatchObject({ glossaryIssues: false, pageNumber: 0 });
    });

    it("is operable with the keyboard (C11)", async () => {
      const user = userEvent.setup();
      renderToolbar("", 3);
      glossaryButton().focus();
      await user.keyboard("{Enter}");
      expect(params()).toMatchObject({ glossaryIssues: true });
      await user.keyboard(" ");
      expect(params()).toMatchObject({ glossaryIssues: false });
    });

    it("moves focus to the Modules filter when turning the chip off hides it (H9)", async () => {
      const user = userEvent.setup();
      const { container } = renderToolbar("?glossaryIssues=true", 0);

      await user.click(glossaryButton());

      expect(params()).toMatchObject({ glossaryIssues: false });
      expect(glossaryButtons()).toHaveLength(0);
      const modules = desktopRow(container).querySelector("button");
      expect(modules?.textContent).toContain("Modules");
      expect(document.activeElement).toBe(modules);
    });

    it("moves focus to Show Results when the chip hides inside the mobile sheet (H10)", async () => {
      const user = userEvent.setup();
      const { container } = renderToolbar("?glossaryIssues=true", 0);
      const sheet = openMobileSheet(container);

      await user.click(within(sheet).getByRole("button", { name: /Glossary issues/ }));

      expect(within(sheet).queryByRole("button", { name: /Glossary issues/ })).toBeNull();
      expect(document.activeElement).toBe(
        within(sheet).getByRole("button", { name: "Show Results" }),
      );
    });

    it("keeps the chip visible and focused when turned off with a count above 0 (C12)", async () => {
      const user = userEvent.setup();
      renderToolbar("?glossaryIssues=true", 4);

      await user.click(glossaryButton());

      expect(params()).toMatchObject({ glossaryIssues: false });
      expect(glossaryButton().getAttribute("aria-pressed")).toBe("false");
      expect(document.activeElement).toBe(glossaryButton());
    });

    it("reads the filter from the URL and clears it with Reset, hiding the chip at count 0 (H11)", () => {
      renderToolbar("?glossaryIssues=true&moduleIds=m1", 0);

      expect(glossaryButton().getAttribute("aria-pressed")).toBe("true");
      fireEvent.click(screen.getAllByText("Reset")[0]);
      expect(params()).toMatchObject({ glossaryIssues: false, moduleIds: [] });
      expect(glossaryButtons()).toHaveLength(0);
      expect(screen.queryByText("Reset")).toBeNull();
    });

    it("applies the same rule in a disabled toolbar, where a visible chip is disabled (C9)", () => {
      const { unmount } = renderToolbar("", 0, true);
      expect(glossaryButtons()).toHaveLength(0);
      unmount();

      renderToolbar("?glossaryIssues=true", 0, true);
      expect(glossaryButton().closest("fieldset")?.disabled).toBe(true);
    });
  });
});
