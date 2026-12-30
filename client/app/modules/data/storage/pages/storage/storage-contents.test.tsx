import { render, screen, fireEvent, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";

const navigate = vi.fn();
let locationSearch = "";
let storageData: unknown;
let isLoading = false;
let isFetching = false;

vi.mock("react-router", () => ({
  useNavigate: () => navigate,
  useLocation: () => ({ search: locationSearch }),
}));
vi.mock("@/modules/data/hooks/use-scoped-path", () => ({
  useStoragePath: () => "/console/storage",
}));
vi.mock("@/components/ui-kits/dialog/dialog", () => ({
  Dialog: (props: { open: boolean; children: React.ReactNode }) =>
    props.open ? <div data-testid="save-dialog">{props.children}</div> : null,
  // The header's Import dialog (closed here) is built from these.
  DialogContent: (props: { children: React.ReactNode }) => <div>{props.children}</div>,
  DialogFooter: (props: { children: React.ReactNode }) => <div>{props.children}</div>,
  DialogHeader: (props: { children: React.ReactNode }) => <div>{props.children}</div>,
  DialogTitle: (props: { children: React.ReactNode }) => <div>{props.children}</div>,
}));
vi.mock(
  "@/cross-modules/storage/pages/storage-configuration/save-storage-configuration/save-storage-configuration",
  () => ({
    SaveStorageConfiguration: (props: {
      configuration?: { name?: string; storageStrategy?: string };
      onClose: (open: boolean) => void;
    }) => (
      <div>
        <span>
          {props.configuration
            ? `editing ${props.configuration.name} (${props.configuration.storageStrategy})`
            : "adding"}
        </span>
        <button onClick={() => props.onClose(false)}>close-dialog</button>
      </div>
    ),
  }),
);
vi.mock("@/modules/data/storage/hooks/use-storage-configuration", () => ({
  useGetStorageConfigurations: () => ({ data: storageData, isLoading, isFetching }),
}));
vi.mock("@/modules/data/storage/pages/storage-detail/storage-detail", () => ({
  StorageDetail: () => <div data-testid="storage-detail" />,
}));
vi.mock("@/modules/data/storage/pages/storage/components/storage-details-drawer/storage-details-drawer", () => ({
  StorageDetailsDrawer: (props: {
    open?: boolean;
    storage?: { name?: string };
    onEdit?: (storage: unknown) => void;
  }) =>
    props.open ? (
      <div data-testid="details-drawer">
        {props.storage?.name}
        <button onClick={() => props.onEdit?.(props.storage)}>drawer-edit</button>
      </div>
    ) : null,
}));
vi.mock("@/modules/data/storage/pages/storage/components/storage-filters-toolbar/storage-filters-toolbar", () => ({
  StorageFiltersToolbar: (props: { onChange: (key: string, value: string) => void; onReset: () => void; onAddConfiguration: () => void; actions?: React.ReactNode }) => (
    <div data-testid="filters">
      {props.actions}
      <button onClick={() => props.onChange("search", "azure")}>set-search</button>
      <button onClick={props.onReset}>reset</button>
      <button onClick={props.onAddConfiguration}>add</button>
    </div>
  ),
}));
// The real card renders the title and provider line; the buttons drive the page's handlers.
vi.mock("@/modules/data/storage/pages/storage/components/storage-card/storage-card", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@/modules/data/storage/pages/storage/components/storage-card/storage-card")>();
  return {
    ...actual,
    StorageCard: (props: { data: { title: string; provider: string; id: string }; onClick: (id: string) => void; onViewDetails: (id: string) => void; onEdit: (id: string) => void; onRemove: (id: string) => void; select?: React.ReactNode }) => (
      <div data-testid="card">
        <actual.StorageCard data={props.data} onClick={props.onClick} select={props.select} />
        <button onClick={() => props.onClick(props.data.id)}>open-{props.data.id}</button>
        <button onClick={() => props.onViewDetails(props.data.id)}>details-{props.data.id}</button>
        <button onClick={() => props.onEdit(props.data.id)}>edit-{props.data.id}</button>
        <button onClick={() => props.onRemove(props.data.id)}>remove-{props.data.id}</button>
      </div>
    ),
  };
});

import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { StorageContents, StorageContentsWrapper } from "@/modules/data/storage/pages/storage/storage-contents";
import { storageConfigTransferApi } from "@/modules/data/storage/components/storage-config-transfer/storage-config-transfer-actions";

const renderContents = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <TooltipProvider>
        <StorageContents />
      </TooltipProvider>
    </QueryClientProvider>,
  );

const configs = [
  { itemId: "1", name: "Alpha", storageStrategy: "Amazon" },
  { itemId: "2", name: "Default", storageStrategy: "Azure" },
  { itemId: "3", name: "Beta", storageStrategy: "S3Compatible" },
  { itemId: "4", name: "Gamma", storageStrategy: "Sftp" },
];

beforeEach(() => {
  vi.clearAllMocks();
  locationSearch = "";
  storageData = configs;
  isLoading = false;
  isFetching = false;
});

describe("StorageContentsWrapper", () => {
  it("renders the detail view when an id query param is present", () => {
    locationSearch = "?id=abc";
    render(<TooltipProvider><StorageContentsWrapper /></TooltipProvider>);
    expect(screen.getByTestId("storage-detail")).toBeInTheDocument();
  });

  it("renders the list view when no id is present", () => {
    locationSearch = "";
    render(
      <QueryClientProvider client={new QueryClient()}>
        <TooltipProvider><StorageContentsWrapper /></TooltipProvider>
      </QueryClientProvider>,
    );
    expect(screen.getByTestId("filters")).toBeInTheDocument();
  });
});

describe("StorageContents", () => {
  it("shows skeletons while loading", () => {
    isLoading = true;
    const { container } = renderContents();
    expect(container.querySelectorAll(".animate-pulse").length).toBeGreaterThan(0);
  });

  it("renders a card per configuration with Default hoisted first", () => {
    renderContents();
    const cards = screen.getAllByTestId("card");
    expect(cards).toHaveLength(4);
    // Default is moved to the front.
    expect(cards[0]).toHaveTextContent("Default");
  });

  it("titles each card with the configuration name and its provider label", () => {
    renderContents();
    const cards = screen.getAllByTestId("card");
    const titles = cards.map((card) => within(card).getByRole("heading").textContent);
    expect(titles).toEqual(["Default", "Alpha", "Beta", "Gamma"]);
    expect(within(cards[0]).getByText("Azure")).toBeInTheDocument();
    expect(within(cards[1]).getByText("AWS")).toBeInTheDocument();
    expect(within(cards[2]).getByText("AWS S3 Compatible")).toBeInTheDocument();
    // "Sftp" is not a stored provider value: it shows as Other, never SFTP.
    expect(within(cards[3]).getByText("Other")).toBeInTheDocument();
    expect(screen.queryByText("SFTP")).not.toBeInTheDocument();
  });

  it("shows an AWS configuration as its name with AWS, not SFTP", () => {
    storageData = [{ itemId: "c1", name: "My bucket", storageStrategy: "AWS" }];
    renderContents();
    const card = screen.getByTestId("card");
    expect(within(card).getByRole("heading", { name: "My bucket" })).toHaveAttribute("title", "My bucket");
    expect(within(card).getByText("AWS")).toBeInTheDocument();
    expect(card).not.toHaveTextContent("SFTP");
  });

  it("titles a configuration without a name with its provider label", () => {
    storageData = [{ itemId: "c1", name: "", storageStrategy: "AWS" }];
    renderContents();
    const card = screen.getByTestId("card");
    expect(within(card).getByRole("heading", { name: "AWS" })).toBeInTheDocument();
    expect(within(card).getAllByText("AWS")).toHaveLength(2);
  });

  it("navigates on card click", () => {
    renderContents();
    fireEvent.click(screen.getByText("open-1"));
    expect(navigate).toHaveBeenCalledWith("/console/storage?id=1");
  });

  it("opens the details drawer for a configuration", () => {
    renderContents();
    fireEvent.click(screen.getByText("details-3"));
    expect(screen.getByTestId("details-drawer")).toHaveTextContent("Beta");
  });

  it("filters configurations by search", () => {
    renderContents();
    fireEvent.click(screen.getByText("set-search"));
    // Only the Azure ("Default") configuration matches "azure".
    const cards = screen.getAllByTestId("card");
    expect(cards).toHaveLength(1);
    expect(cards[0]).toHaveTextContent("Default");
  });

  it("resets filters back to all configurations", () => {
    renderContents();
    fireEvent.click(screen.getByText("set-search"));
    expect(screen.getAllByTestId("card")).toHaveLength(1);
    fireEvent.click(screen.getByText("reset"));
    expect(screen.getAllByTestId("card")).toHaveLength(4);
  });

  it("shows the empty state when no configurations exist", () => {
    storageData = [];
    renderContents();
    expect(screen.getByText("No storage configurations found.")).toBeInTheDocument();
  });

  it("adds a configuration in place instead of opening Blocks OS", () => {
    const openSpy = vi.spyOn(window, "open").mockImplementation(() => null);
    renderContents();
    expect(screen.queryByTestId("save-dialog")).not.toBeInTheDocument();
    fireEvent.click(screen.getByText("add"));
    expect(screen.getByTestId("save-dialog")).toHaveTextContent("adding");
    expect(openSpy).not.toHaveBeenCalled();
    openSpy.mockRestore();
  });

  it("edits a card's configuration in the same dialog", () => {
    renderContents();
    fireEvent.click(screen.getByText("edit-3"));
    expect(screen.getByTestId("save-dialog")).toHaveTextContent("editing Beta (S3Compatible)");
    fireEvent.click(screen.getByText("close-dialog"));
    expect(screen.queryByTestId("save-dialog")).not.toBeInTheDocument();
  });

  it("hands an Amazon configuration to the dialog as AWS", () => {
    renderContents();
    fireEvent.click(screen.getByText("edit-1"));
    expect(screen.getByTestId("save-dialog")).toHaveTextContent("editing Alpha (AWS)");
  });

  it("edits from the details drawer, closing the drawer first", () => {
    renderContents();
    fireEvent.click(screen.getByText("details-3"));
    fireEvent.click(screen.getByText("drawer-edit"));
    expect(screen.queryByTestId("details-drawer")).not.toBeInTheDocument();
    expect(screen.getByTestId("save-dialog")).toHaveTextContent("editing Beta (S3Compatible)");
  });

  it("starts Add empty after an Edit", () => {
    renderContents();
    fireEvent.click(screen.getByText("edit-3"));
    fireEvent.click(screen.getByText("close-dialog"));
    fireEvent.click(screen.getByText("add"));
    expect(screen.getByTestId("save-dialog")).toHaveTextContent("adding");
  });

  it("handles non-array data defensively", () => {
    storageData = null;
    renderContents();
    expect(screen.getByText("No storage configurations found.")).toBeInTheDocument();
  });

  it("calls the remove handler (console error) without throwing", () => {
    const spy = vi.spyOn(console, "error").mockImplementation(() => {});
    renderContents();
    fireEvent.click(screen.getByText("remove-1"));
    expect(spy).toHaveBeenCalled();
    spy.mockRestore();
  });
});

describe("StorageContents export selection", () => {
  const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

  it("exports only the ticked configurations by itemId and clears the ticks after the export starts", async () => {
    const start = vi
      .spyOn(storageConfigTransferApi, "startExport")
      .mockResolvedValue({ jobId: "j1", status: "Queued" } as never);
    renderContents();

    // Default is built in and never exported, so it has no checkbox.
    expect(screen.queryByRole("checkbox", { name: "Select Default" })).toBeNull();
    fireEvent.click(screen.getByRole("checkbox", { name: "Select Beta" }));
    expect(navigate).not.toHaveBeenCalled();
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    fireEvent.click(exportButton());

    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["3"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
    expect(screen.getByRole("checkbox", { name: "Select Beta" }).getAttribute("aria-checked")).toBe("false");
  });

  it("ticks every shown configuration but Default from the header checkbox", () => {
    renderContents();
    fireEvent.click(screen.getByRole("checkbox", { name: "Select all" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (3)");
  });
});
