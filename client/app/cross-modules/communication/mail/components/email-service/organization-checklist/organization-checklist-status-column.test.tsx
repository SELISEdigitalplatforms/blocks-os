import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { OrganizationChecklistData } from "@blocks-communication/mail/hooks/use-template-copy";
import { OrganizationChecklist } from "./organization-checklist";

const data: OrganizationChecklistData = {
  organizations: [
    { itemId: "acme", name: "Acme Corp" },
    { itemId: "globex", name: "Globex" },
  ],
  copies: new Map(),
  isLoading: false,
  isError: false,
  refetch: vi.fn(),
  hasNextPage: false,
  fetchNextPage: vi.fn(),
  isFetchingNextPage: false,
  copiesLoading: false,
  copiesError: false,
  refetchCopies: vi.fn(),
};

describe("OrganizationChecklist with a host's status column (Default for organizations)", () => {
  it("shows the host's heading and per-row text in place of the copy statuses", () => {
    render(
      <OrganizationChecklist
        idPrefix="status-organization"
        data={data}
        existing="keep"
        selected={new Map([["acme", "Acme Corp"]])}
        onSelectedChange={vi.fn()}
        statusColumn={{ heading: "Default today", textOf: (id) => `today:${id}` }}
      />,
    );
    expect(screen.getByText("Default today")).toBeTruthy();
    expect(screen.getByText("today:acme")).toBeTruthy();
    expect(screen.getByText("today:globex")).toBeTruthy();
    expect(screen.queryByText("Creates a copy")).toBeNull();
    expect(screen.queryByText("Keeps using the Default template")).toBeNull();
    // §4: rows wrap and names are not truncated.
    expect(screen.getByText("Acme Corp").className).toContain("break-words");
    expect(screen.getByText("Acme Corp").className).not.toContain("truncate");
    expect(screen.getByText("today:acme").className).toContain("break-words");
    expect(screen.getByText("today:acme").className).not.toContain("shrink-0");
  });

  it("keeps the copy statuses and no extra heading without it", () => {
    render(
      <OrganizationChecklist
        idPrefix="copy-organization"
        data={data}
        existing="keep"
        selected={new Map()}
        onSelectedChange={vi.fn()}
      />,
    );
    expect(screen.queryByText("Default today")).toBeNull();
    expect(screen.getAllByText("Keeps using the Default template")).toHaveLength(2);
    expect(screen.getAllByText("Keeps using the Default template")[0].className).toContain(
      "shrink-0",
    );
  });
});
