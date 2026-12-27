import { describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";

const recorded = vi.hoisted(() => ({ filters: [] as unknown[] }));

// Record the filter definitions the toolbar hands to the real FilterToolbar.
vi.mock("@/components/filter-toolbar", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/components/filter-toolbar")>();
  const RecordingFilterToolbar = (props: React.ComponentProps<typeof actual.FilterToolbar>) => {
    recorded.filters = props.filters as unknown[];
    return <actual.FilterToolbar {...props} />;
  };
  return { ...actual, FilterToolbar: RecordingFilterToolbar };
});

import { StorageFiltersToolbar } from "@/modules/data/storage/pages/storage/components/storage-filters-toolbar/storage-filters-toolbar";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

function renderToolbar(overrides = {}) {
  const props = {
    filters: { search: "", providers: [], types: [] },
    onChange: vi.fn(),
    onReset: vi.fn(),
    onAddConfiguration: vi.fn(),
    onConnectStorage: vi.fn(),
    ...overrides,
  };
  render(<StorageFiltersToolbar {...props} />);
  return props;
}

describe("StorageFiltersToolbar", () => {
  it("renders the search filter control", () => {
    renderToolbar();
    expect(screen.getAllByPlaceholderText("Search...").length).toBeGreaterThan(0);
  });

  it("renders the provider multi-select label", () => {
    renderToolbar();
    expect(screen.getAllByText("Provider").length).toBeGreaterThan(0);
  });

  it("offers the four providers with helper labels and keys, and no Other option", () => {
    renderToolbar();
    const providerFilter = recorded.filters.find(
      (filter) => (filter as { key: string }).key === "providers",
    ) as { props: { options: { label: string; value: string }[] } };
    expect(providerFilter.props.options).toEqual([
      { label: "AWS", value: "aws" },
      { label: "Azure", value: "azure" },
      { label: "SFTP", value: "sftp" },
      { label: "AWS S3 Compatible", value: "s3compatible" },
    ]);
  });

  it("invokes onAddConfiguration from the Add menu", async () => {
    const user = userEvent.setup();
    const props = renderToolbar();
    await user.click(screen.getByRole("button", { name: /^Add$/ }));
    await user.click(await screen.findByText("Add Configuration"));
    expect(props.onAddConfiguration).toHaveBeenCalledTimes(1);
  });
});

describe("StorageFiltersToolbar access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <StorageFiltersToolbar
          filters={{ search: "", providers: [], types: [] }}
          onChange={vi.fn()}
          onReset={vi.fn()}
          onAddConfiguration={vi.fn()}
          onConnectStorage={vi.fn()}
        />
      </WithGrants>,
    );

  it("view only: no Add", () => {
    renderAs(["storage::view"]);
    expect(screen.queryByRole("button", { name: /Add/ })).toBeNull();
  });

  it("storage::edit brings Add", () => {
    renderAs(["storage::view", "storage::edit"]);
    expect(screen.getByRole("button", { name: /Add/ })).toBeInTheDocument();
  });
});
