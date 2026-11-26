import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { describe, expect, it } from "vitest";
import "@/modules/localization/i18n";
import { LocalizationBreadcrumb } from "./localization-breadcrumb";

const renderAt = (pathname: string, currentTitle?: string) =>
  render(
    <MemoryRouter initialEntries={[pathname]}>
      <LocalizationBreadcrumb currentTitle={currentTitle} />
    </MemoryRouter>,
  );

const crumbTexts = () =>
  Array.from(document.querySelectorAll('ol > li:not([aria-hidden="true"])')).map((li) =>
    li.textContent?.trim(),
  );

describe("LocalizationBreadcrumb", () => {
  it("shows Translations > key name on a key detail page, without App, project id, Services or Translations path crumbs", () => {
    renderAt("/app/a92ff84d-7c51/services/language/translations/efff20da-3f50", "DUMMY_KEY_00817");
    expect(crumbTexts()).toEqual(["Translations", "DUMMY_KEY_00817"]);
    const link = screen.getByRole("link", { name: "Translations" });
    expect(link.getAttribute("href")).toBe("/app/a92ff84d-7c51/services/language");
    expect(screen.getByText("DUMMY_KEY_00817").getAttribute("aria-current")).toBe("page");
  });

  it("names the section and the fixed sub page", () => {
    renderAt("/app/p1/services/language/export-history");
    expect(crumbTexts()).toEqual(["Translations", "Export history"]);
  });

  it("links module and glossary details back to their lists", () => {
    renderAt("/app/p1/services/modules/m1", "Checkout");
    expect(crumbTexts()).toEqual(["Modules", "Checkout"]);
    expect(screen.getByRole("link", { name: "Modules" }).getAttribute("href")).toBe(
      "/app/p1/services/modules",
    );
  });

  it("falls back to the path label while the name is not loaded yet", () => {
    renderAt("/app/p1/services/glossary/g1");
    expect(crumbTexts()).toEqual(["Glossary", "G1"]);
  });
});
