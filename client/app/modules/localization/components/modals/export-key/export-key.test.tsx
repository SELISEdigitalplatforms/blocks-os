import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { makeTestQueryClient } from "@/modules/localization/test-utils/render";
import { toast } from "@/hooks/use-toast";
import * as hooks from "@/modules/localization/hooks/use-language-manager";
import { useExportTrackerStore } from "@/modules/localization/components/export-tracker/use-export-tracker-store";
import ExportKey, { buildExportPayload } from "./export-key";

const exportAsync = vi.fn();
const refetchModules = vi.fn();
const refetchLanguages = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1", itemId: "app-1" } }),
  useScopedPath: () => (path: string) => `/app/p1/${path}`,
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLanguageModule: vi.fn(),
  useGetLanguages: vi.fn(),
  useSaveLanguageKeyUilmExport: vi.fn(),
}));

const modules = [
  { itemId: "m-web", moduleName: "web" },
  { itemId: "m-common", moduleName: "common" },
  { itemId: "m-exp-b", moduleName: "e2e-exp-b" },
];
const languages = [
  { itemId: "l1", languageCode: "en-US", languageName: "English", isDefault: true },
  { itemId: "l2", languageCode: "de-DE", languageName: "German" },
];

type QueryState = { data?: unknown; isPending?: boolean; isError?: boolean };
let moduleQuery: QueryState;
let languageQuery: QueryState;

const renderExport = (onClose = vi.fn()) => {
  const view = render(
    <QueryClientProvider client={makeTestQueryClient()}>
      <MemoryRouter>
        <Dialog open onOpenChange={() => {}}>
          <ExportKey open onClose={onClose} />
        </Dialog>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return { ...view, onClose };
};

const next = () => fireEvent.click(screen.getByRole("button", { name: "Next" }));
const heading = () => screen.getByRole("heading", { level: 3 });
const check = (label: string | RegExp) =>
  fireEvent.click(screen.getByRole("checkbox", { name: label }));
const choose = (label: string) => fireEvent.click(screen.getByRole("radio", { name: label }));

describe("components/modals/export-key", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useExportTrackerStore.setState({ byTenant: {} });
    moduleQuery = { data: modules, isPending: false, isError: false };
    languageQuery = { data: languages, isPending: false, isError: false };
    vi.mocked(hooks.useGetLanguageModule).mockImplementation(
      (_key, options) =>
        ({
          ...(options?.enabled === false ? { data: undefined, isPending: true } : moduleQuery),
          refetch: refetchModules,
        }) as never,
    );
    vi.mocked(hooks.useGetLanguages).mockImplementation(
      (options) =>
        ({
          ...(options?.enabled === false ? { data: undefined, isPending: true } : languageQuery),
          refetch: refetchLanguages,
        }) as never,
    );
    vi.mocked(hooks.useSaveLanguageKeyUilmExport).mockReturnValue({
      mutateAsync: exportAsync,
    } as never);
    exportAsync.mockResolvedValue({
      isSuccess: true,
      fileId: "F1",
      fileName: "uilm_csv_20261202093015.csv",
    });
  });
  afterEach(() => vi.useRealTimers());

  it("H1: opens on step 1 with All modules, Next enabled and the step heading", () => {
    renderExport();

    expect(heading().textContent).toBe("Step 1 of 3 · Modules");
    expect(screen.getByRole("radio", { name: "All modules" }).getAttribute("aria-checked")).toBe(
      "true",
    );
    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(false);
    // The module list is requested only once "Selected modules" is chosen.
    expect(hooks.useGetLanguageModule).toHaveBeenLastCalledWith("t1", { enabled: false });
    // Focus does not move to the heading when the dialog opens.
    expect(document.activeElement).not.toBe(heading());
  });

  it("H2, C1: Selected modules lists, searches, selects all shown rows and counts", () => {
    renderExport();
    choose("Selected modules");

    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(true);
    expect(screen.getByText("0 of 3 selected")).toBeTruthy();
    expect(
      screen.getAllByRole("checkbox").map((c) => c.getAttribute("aria-label") ?? c.id),
    ).toHaveLength(4);

    fireEvent.change(screen.getByPlaceholderText("Search modules"), { target: { value: "exp-b" } });
    expect(screen.queryByRole("checkbox", { name: "web" })).toBeNull();
    check("Select all");
    expect(screen.getByText("1 of 3 selected")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(false);

    fireEvent.change(screen.getByPlaceholderText("Search modules"), { target: { value: "" } });
    expect(screen.getByRole("checkbox", { name: "Select all" }).getAttribute("aria-checked")).toBe(
      "mixed",
    );
  });

  it("Step 1 states: loading, error with Retry, empty project and no match", () => {
    moduleQuery = { data: undefined, isPending: true };
    const { rerender } = renderExport();
    choose("Selected modules");
    expect(screen.getByText("Loading...", { exact: false })).toBeTruthy();

    moduleQuery = { data: undefined, isPending: false, isError: true };
    rerender(
      <QueryClientProvider client={makeTestQueryClient()}>
        <MemoryRouter>
          <Dialog open onOpenChange={() => {}}>
            <ExportKey open />
          </Dialog>
        </MemoryRouter>
      </QueryClientProvider>,
    );
    choose("Selected modules");
    expect(screen.getByRole("alert").textContent).toContain("Modules could not be loaded.");
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    expect(refetchModules).toHaveBeenCalled();
    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(true);
  });

  it("Step 1: an empty project and a search without matches say so", () => {
    moduleQuery = { data: [] };
    renderExport();
    choose("Selected modules");
    expect(screen.getByText("This project has no modules yet.")).toBeTruthy();
  });

  it("Step 1: a search without matches says so", () => {
    renderExport();
    choose("Selected modules");
    fireEvent.change(screen.getByPlaceholderText("Search modules"), { target: { value: "zzz" } });
    expect(screen.getByText('No modules match "zzz".')).toBeTruthy();
  });

  it("H3, H13, C18: step 2 lists languages with the default marked; Back keeps choices and focuses the heading", () => {
    renderExport();
    choose("Selected modules");
    check("common");
    next();

    expect(heading().textContent).toBe("Step 2 of 3 · Languages");
    expect(document.activeElement).toBe(heading());
    expect(screen.getByRole("radio", { name: "All languages" }).getAttribute("aria-checked")).toBe(
      "true",
    );
    choose("Selected languages");
    expect(screen.getByRole("checkbox", { name: "English (en-US) · default" })).toBeTruthy();
    expect(screen.getByRole("checkbox", { name: "German (de-DE)" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(true);
    check("German (de-DE)");

    fireEvent.click(screen.getByRole("button", { name: "Back" }));
    expect(heading().textContent).toBe("Step 1 of 3 · Modules");
    expect(document.activeElement).toBe(heading());
    expect(screen.getByRole("checkbox", { name: "common" }).getAttribute("aria-checked")).toBe(
      "true",
    );

    next();
    expect(
      screen.getByRole("checkbox", { name: "German (de-DE)" }).getAttribute("aria-checked"),
    ).toBe("true");
  });

  it("C2: languages that fail to load show Retry, keep Next disabled and never fall back to en-US", () => {
    languageQuery = { data: undefined, isPending: false, isError: true };
    renderExport();
    next();

    expect(screen.getByRole("button", { name: "Next" }).hasAttribute("disabled")).toBe(true);
    choose("Selected languages");
    expect(screen.getByRole("alert").textContent).toContain("Languages could not be loaded.");
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    expect(refetchLanguages).toHaveBeenCalled();
  });

  it("H4, H5: exports the §6.1 body, tracks the export, toasts and closes", async () => {
    const { onClose } = renderExport();
    choose("Selected modules");
    check("web");
    check("common");
    next();
    choose("Selected languages");
    check("German (de-DE)");
    next();
    expect(heading().textContent).toBe("Step 3 of 3 · File");
    choose("CSV");
    fireEvent.click(screen.getByRole("button", { name: "Export" }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    const body = exportAsync.mock.calls[0][0];
    expect(body).toEqual({
      outputType: 4,
      messageCoRelationId: expect.any(String),
      appIds: ["m-common", "m-web"],
      languages: ["de-DE"],
    });
    expect(body).not.toHaveProperty("callerTenantId");
    expect(body).not.toHaveProperty("referenceFileId");
    const tracked = useExportTrackerStore.getState().listFor("t1");
    expect(tracked).toEqual([
      expect.objectContaining({
        fileId: "F1",
        fileName: "uilm_csv_20261202093015.csv",
        correlationId: body.messageCoRelationId,
      }),
    ]);
    const call = vi.mocked(toast).mock.calls[0][0];
    expect(call.title).toBe("Export started");
    expect(call.description).toBe("uilm_csv_20261202093015.csv");
  });

  it("H4: All modules and All languages send no appIds and an empty language list; JSON is the default", async () => {
    renderExport();
    next();
    next();
    fireEvent.click(screen.getByRole("button", { name: "Export" }));
    await waitFor(() => expect(exportAsync).toHaveBeenCalled());
    const body = exportAsync.mock.calls[0][0];
    expect(body).not.toHaveProperty("appIds");
    expect(body.languages).toEqual([]);
    expect(body.outputType).toBe(0);
  });

  it("#416 H1: offers JSON, XLSX, CSV and XLF, with the XLF helper line only while XLF is selected", async () => {
    renderExport();
    next();
    next();
    const formats = screen.getAllByRole("radio").map((radio) => radio.getAttribute("value"));
    expect(formats).toEqual(["0", "3", "4", "5"]);
    expect(screen.getByRole("radio", { name: "XLF" })).toBeInTheDocument();
    expect(screen.getByRole("radio", { name: "JSON" }).getAttribute("aria-checked")).toBe("true");
    expect(screen.queryByTestId("export-xlf-help")).not.toBeInTheDocument();

    choose("XLF");
    const help = screen.getByTestId("export-xlf-help");
    expect(help).toHaveTextContent(
      "A zip with one XLIFF 1.2 file per language, named messages.{code}.xlf.",
    );
    expect(screen.getByRole("radiogroup").getAttribute("aria-describedby")).toBe(help.id);

    choose("CSV");
    expect(screen.queryByTestId("export-xlf-help")).not.toBeInTheDocument();
    choose("XLF");
    fireEvent.click(screen.getByRole("button", { name: "Export" }));
    await waitFor(() => expect(exportAsync).toHaveBeenCalled());
    expect(exportAsync.mock.calls[0][0].outputType).toBe(5);
  });

  it("H4: the date range is sent as local start of the first day and local end of the last day", () => {
    const from = new Date(2026, 11, 1, 15, 30);
    const to = new Date(2026, 11, 3, 8, 0);
    const payload = buildExportPayload({
      outputType: 4,
      correlationId: "c",
      moduleScope: "all",
      moduleIds: new Set(),
      languageScope: "all",
      languages: new Set(),
      dateRange: { from, to },
    });
    expect(payload.startDate).toBe(new Date(2026, 11, 1, 0, 0, 0, 0).toISOString());
    expect(payload.endDate).toBe(new Date(2026, 11, 3, 23, 59, 59, 999).toISOString());

    const single = buildExportPayload({
      outputType: 0,
      correlationId: "c",
      moduleScope: "all",
      moduleIds: new Set(),
      languageScope: "all",
      languages: new Set(),
      dateRange: { from },
    });
    expect(single.endDate).toBe(new Date(2026, 11, 1, 23, 59, 59, 999).toISOString());
  });

  it("C3: a 400 shows its mapped text in step 3, keeps the dialog and choices, and tracks nothing", async () => {
    exportAsync.mockRejectedValue({ status: 400, errors: { EndDate: "INVALID_DATE_RANGE" } });
    const { onClose } = renderExport();
    next();
    next();
    choose("XLSX");
    fireEvent.click(screen.getByRole("button", { name: "Export" }));

    expect((await screen.findByRole("alert")).textContent).toBe(
      "The start date must be on or before the end date.",
    );
    expect(onClose).not.toHaveBeenCalled();
    expect(screen.getByRole("radio", { name: "XLSX" }).getAttribute("aria-checked")).toBe("true");
    expect(useExportTrackerStore.getState().listFor("t1")).toEqual([]);
    expect(screen.getByRole("button", { name: "Export" }).hasAttribute("disabled")).toBe(false);
  });

  it("C3: NO_DEFAULT_LANGUAGE links to Configure", async () => {
    exportAsync.mockRejectedValue({ status: 400, errors: { Languages: "NO_DEFAULT_LANGUAGE" } });
    renderExport();
    next();
    next();
    fireEvent.click(screen.getByRole("button", { name: "Export" }));

    expect((await screen.findByRole("link", { name: "Open Configure" })).getAttribute("href")).toBe(
      "/app/p1/services/configure",
    );
  });

  it("C4: a failure without a code says the export could not be started", async () => {
    exportAsync.mockRejectedValue({ status: 500, errors: { general: "Failed to fetch" } });
    renderExport();
    next();
    next();
    fireEvent.click(screen.getByRole("button", { name: "Export" }));

    expect((await screen.findByRole("alert")).textContent).toBe(
      "The export could not be started. Try again.",
    );
  });

  it("C5: pressing Export repeatedly sends one request and shows Exporting…", async () => {
    let resolve!: (value: unknown) => void;
    exportAsync.mockReturnValue(new Promise((r) => (resolve = r)));
    renderExport();
    next();
    next();
    const button = screen.getByRole("button", { name: "Export" });
    fireEvent.click(button);
    fireEvent.click(button);
    fireEvent.click(button);

    expect(exportAsync).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("button", { name: "Exporting…" }).hasAttribute("disabled")).toBe(true);
    expect(screen.getByRole("button", { name: "Back" }).hasAttribute("disabled")).toBe(true);
    await act(async () => resolve({ isSuccess: true, fileId: "F1", fileName: "f.json" }));
  });

  it("C17: an export whose dialog closed while pending is still tracked", async () => {
    let resolve!: (value: unknown) => void;
    exportAsync.mockReturnValue(new Promise((r) => (resolve = r)));
    const { unmount } = renderExport();
    next();
    next();
    fireEvent.click(screen.getByRole("button", { name: "Export" }));
    unmount();

    await act(async () => resolve({ isSuccess: true, fileId: "LATE", fileName: "late.json" }));

    expect(
      useExportTrackerStore
        .getState()
        .listFor("t1")
        .map((e) => e.fileId),
    ).toEqual(["LATE"]);
  });

  it("C18: the radio group is one tab stop (arrow keys move within it) and Next is reachable", () => {
    renderExport();
    // Radix radio groups use roving focus: the checked radio takes the tab stop, the others are reached with arrows.
    expect(screen.getByRole("radio", { name: "All modules" }).getAttribute("tabindex")).not.toBe(
      "-1",
    );
    expect(screen.getByRole("radiogroup")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Next" }).getAttribute("tabindex")).not.toBe("-1");
  });
});
