import "@/modules/localization/i18n";
import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { describe, expect, it, vi } from "vitest";

import { LanguageLogs } from "./language-logs";

vi.mock("../localization-timeline/localization-timeline", () => ({
  default: ({ cardTitle }: { cardTitle: string }) => <div>{cardTitle}</div>,
}));

describe("language-module/language-logs", () => {
  it("should render the activity log timeline", () => {
    render(
      <MemoryRouter initialEntries={["/app/abc/services/language/logs"]}>
        <LanguageLogs />
      </MemoryRouter>,
    );
    // The card title and the breadcrumb's current page, which follows "Translations".
    expect(screen.getAllByText("Activity log")).toHaveLength(2);
    expect(screen.getByRole("link", { name: "Translations" }).getAttribute("href")).toBe(
      "/app/abc/services/language",
    );
  });
});
