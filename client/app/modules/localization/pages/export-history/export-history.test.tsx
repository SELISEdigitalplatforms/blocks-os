import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { toast } from "@/hooks/use-toast";
import { useGetExportHistory } from "@/modules/localization/hooks/use-language-manager";
import { downloadExportFile } from "@/modules/localization/components/export-tracker/download-export";
import { ExportHistory } from "./export-history";

let filterChange:
  ((next: { search?: string; startDate?: string; endDate?: string }) => void) | undefined;

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
  TooltipProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  Tooltip: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipTrigger: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipContent: ({ children }: { children: React.ReactNode }) => (
    <span role="tooltip">{children}</span>
  ),
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetExportHistory: vi.fn(),
}));
vi.mock("@/modules/localization/components/export-tracker/download-export", () => ({
  downloadExportFile: vi.fn(),
}));
vi.mock("./export-history-filters", () => ({
  ExportHistoryFilters: ({ onChange }: { onChange: typeof filterChange }) => {
    filterChange = onChange;
    return <div data-testid="export-history-filters" />;
  },
}));

const mockHistory = vi.mocked(useGetExportHistory);
const mockDownload = vi.mocked(downloadExportFile);
const ROUTE = { route: "/app/abc/services/language/export-history" };

const rows = [
  {
    fileId: "run",
    fileName: "uilm_csv_1.csv",
    createDate: "2026-12-02T09:30:00Z",
    createdBy: "u",
    status: "InProgress",
    outputType: "Csv",
    languages: ["de-DE"],
    moduleIds: [],
    keyCount: null,
  },
  {
    fileId: "ok",
    fileName: "uilm_json_2.json",
    createDate: "2026-12-02T09:00:00Z",
    createdBy: "u",
    status: "Ready",
    outputType: "Json",
    languages: [],
    moduleIds: ["m1", "m2"],
    keyCount: 240,
  },
  {
    fileId: "bad",
    fileName: "uilm_xlsx_3.xlsx",
    createDate: "2026-12-02T08:00:00Z",
    createdBy: "u",
    status: "Failed",
    outputType: "Xlsx",
    languages: [],
    moduleIds: [],
    errorCode: "XLSX_CELL_TOO_LONG",
    errorMessage:
      "Key common/LEGAL_TEXT has a de-DE value longer than Excel allows (32,767 characters). Export as CSV or JSON.",
  },
  {
    fileId: "old",
    fileName: "uilm_json_old.json",
    createDate: "2026-01-01T00:00:00Z",
    createdBy: "u",
  },
];

const history = (files: unknown[], totalCount = files.length) =>
  mockHistory.mockReturnValue({
    isLoading: false,
    data: { totalCount, uilmExportedFiles: files },
  } as never);

const downloadButton = (fileName: string) =>
  screen.getByRole("button", { name: `Download ${fileName}` });

describe("language-module/export-history", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    filterChange = undefined;
  });

  it("should render skeletons while loading", () => {
    mockHistory.mockReturnValue({ isLoading: true, data: undefined } as never);
    const { container } = renderWithProviders(<ExportHistory />, ROUTE);
    expect(container.querySelectorAll(".animate-pulse").length).toBeGreaterThan(0);
  });

  it("should render the empty state without filters", () => {
    history([]);
    renderWithProviders(<ExportHistory />, ROUTE);
    expect(screen.getByText("No export history found")).toBeTruthy();
    expect(screen.getByTestId("export-history-filters")).toBeTruthy();
  });

  it("H10, C16: shows status, format, languages, modules, keys and created time; old rows show — and download", () => {
    history(rows);
    renderWithProviders(<ExportHistory />, ROUTE);

    for (const name of [
      "File Name",
      "Status",
      "Format",
      "Languages",
      "Modules",
      "Keys",
      "Created",
      "Download",
    ]) {
      expect(screen.getByRole("columnheader", { name })).toBeTruthy();
    }
    expect(screen.getByText("In progress")).toBeTruthy();
    expect(screen.getAllByText("Ready")).toHaveLength(2);
    expect(screen.getByText("Failed")).toBeTruthy();
    expect(screen.getByText(rows[2].errorMessage!)).toBeTruthy();
    expect(screen.getByText("240")).toBeTruthy();
    // Languages: "All", or a count with the codes in a tooltip.
    expect(screen.getByRole("tooltip").textContent).toBe("de-DE");
    expect(screen.getAllByText("—").length).toBeGreaterThanOrEqual(4);
    expect(screen.getAllByText(/Dec 2, 2026, \d{1,2}:\d{2}/)).toHaveLength(3);

    expect(downloadButton("uilm_csv_1.csv").hasAttribute("disabled")).toBe(true);
    expect(downloadButton("uilm_xlsx_3.xlsx").hasAttribute("disabled")).toBe(true);
    expect(downloadButton("uilm_json_2.json").hasAttribute("disabled")).toBe(false);
    expect(downloadButton("uilm_json_old.json").hasAttribute("disabled")).toBe(false);
  });

  it("H14: a Ready row downloads with a fresh URL", async () => {
    mockDownload.mockResolvedValue(undefined);
    history(rows);
    renderWithProviders(<ExportHistory />, ROUTE);

    fireEvent.click(downloadButton("uilm_json_2.json"));

    await waitFor(() => expect(mockDownload).toHaveBeenCalledWith("ok", "t1", "uilm_json_2.json"));
  });

  it("C9: a failed download is reported, not dropped silently", async () => {
    mockDownload.mockRejectedValue(new Error("No download URL"));
    history(rows);
    renderWithProviders(<ExportHistory />, ROUTE);

    fireEvent.click(downloadButton("uilm_json_old.json"));

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          title: "The download could not start. Try again.",
          variant: "destructive",
        }),
      ),
    );
  });

  it("C15: a filter that matches nothing keeps the filters and says so", () => {
    history(rows);
    const view = renderWithProviders(<ExportHistory />, ROUTE);
    history([]);
    act(() => filterChange?.({ search: "zzz-no-match", startDate: "", endDate: "" }));
    view.rerender(<ExportHistory />);

    expect(screen.getByText("No exports match these filters.")).toBeTruthy();
    expect(screen.getByTestId("export-history-filters")).toBeTruthy();
    expect(screen.queryByText("No export history found")).toBeNull();
  });

  it("H11: announces rows that finished since the last refresh", () => {
    history(rows);
    const view = renderWithProviders(<ExportHistory />, ROUTE);
    expect(screen.getByRole("status").textContent).toBe("");

    history([{ ...rows[0], status: "Ready", keyCount: 2 }, ...rows.slice(1)]);
    view.rerender(<ExportHistory />);

    expect(screen.getByRole("status").textContent).toBe("uilm_csv_1.csv is ready");
  });
});
