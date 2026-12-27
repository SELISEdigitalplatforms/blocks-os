import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const { mutateAsync, showErrorToast, showSuccessToast, setupGuide } = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  setupGuide: {
    current: { applications: [] as Array<Record<string, unknown>> },
  },
}));

vi.mock("@/hooks/use-project", () => ({
  useUpdateProject: () => ({ mutateAsync, isPending: false }),
}));
vi.mock("@/hooks/use-domain-setup", () => ({
  useDomainSetupGuide: () => ({ data: setupGuide.current, isLoading: false }),
  useProjectTenantId: () => ({ isInitialized: true, tenantId: "PROJECT-1" }),
}));
vi.mock("@/hooks/use-domain-certificates", () => ({
  useRecheckDomainCertificates: () => ({ mutate: vi.fn(), isPending: false }),
}));
vi.mock("@seliseblocks/genesis-os/utils", () => ({ showErrorToast, showSuccessToast }));
vi.mock("@seliseblocks/genesis-os/components", () => ({
  Button: ({ children, ...props }: React.ComponentProps<"button">) => (
    <button type="button" {...props}>
      {children}
    </button>
  ),
  CopyToClipboardButton: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  RenderConditionally: ({
    condition,
    children,
  }: {
    condition: boolean;
    children: React.ReactNode;
  }) => (condition ? <>{children}</> : null),
}));
vi.mock("./domain-form-dialog", () => ({
  DomainFormDialog: ({ open }: { open: boolean }) => (
    <div data-testid="domain-form" data-open={String(open)} />
  ),
}));
vi.mock("../domain-setup", () => ({
  DomainSetupDialog: ({
    open,
    domain,
    guide,
  }: {
    open: boolean;
    domain?: { domain: string };
    guide?: { apiBaseUrl: string };
  }) => (
    <div
      data-testid="setup-dialog"
      data-open={String(open)}
      data-domain={domain?.domain ?? ""}
      data-api={guide?.apiBaseUrl ?? ""}
    />
  ),
}));

import { createRef } from "react";
import { DomainTable, type DomainTableHandle } from "./domain-table";
import { accessFromGrants, type FeatureAccess } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";

const memberWith = (grants: string[]): FeatureAccess => ({
  status: "ready",
  isOwner: false,
  ownerName: null,
  environment: "prod",
  retry: () => undefined,
  ...accessFromGrants(grants, false),
});

import type { IDomain } from "@/models/project.model";
import type { IDomainCertificateItem } from "@/models/domain-certificate.model";
import type { CertificatesView } from "./certificate-lock";

const domains = [
  { domain: "verified.com", isDomainVerified: true, cookieDomain: ".verified.com" },
  { domain: "pending.com", isDomainVerified: false, cookieDomain: ".pending.com" },
] as unknown as IDomain[];

describe("DomainTable", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setupGuide.current = { applications: [] };
  });

  it("renders a row per domain with status badges", () => {
    render(<DomainTable data={domains} />);
    expect(screen.getByText("verified.com")).toBeTruthy();
    expect(screen.getByText("pending.com")).toBeTruthy();
    expect(screen.getByText("Verified")).toBeTruthy();
    expect(screen.getByText("Unverified")).toBeTruthy();
  });

  it("aligns the search field to the left of the table", () => {
    render(<DomainTable data={domains} />);
    const search = screen.getByPlaceholderText("Search domains...");
    expect(search.parentElement?.parentElement?.className).toContain("justify-start");
    expect(search.className).toContain("w-64");
  });

  it("renders an empty state when there are no domains", () => {
    render(<DomainTable data={[]} />);
    expect(screen.getByText("No domains configured yet.")).toBeTruthy();
    expect(screen.queryByPlaceholderText("Search domains...")).toBeNull();
  });

  it("filters domain names by case-insensitive substring without changing source data", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);

    await user.type(screen.getByPlaceholderText("Search domains..."), "VERIFIED");
    await waitFor(() => expect(visibleDomains()).toEqual(["verified.com"]));
    expect(domains).toHaveLength(2);
    expect(pageIndicator().textContent).toBe("Page 1 of 1");
  });

  it("shows a distinct no-match state without pagination", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);

    await user.type(screen.getByPlaceholderText("Search domains..."), "missing");
    expect(await screen.findByText("No domains match your search.")).toBeTruthy();
    expect(screen.queryByText("No domains configured yet.")).toBeNull();
    expect(screen.queryByRole("navigation", { name: /pagination/i })).toBeNull();
  });

  it("keeps row actions attached to the filtered domain", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.type(screen.getByPlaceholderText("Search domains..."), "pending");
    await waitFor(() => expect(visibleDomains()).toEqual(["pending.com"]));

    await user.click(screen.getByTitle("Set up domain"));
    expect(screen.getByTestId("setup-dialog").getAttribute("data-domain")).toBe("pending.com");
  });

  it("shows configure and set up for unverified domains, connect app for verified ones", () => {
    render(<DomainTable data={domains} />);
    // configure and set up for pending.com only
    expect(screen.getAllByTitle("Configure domain")).toHaveLength(1);
    expect(screen.getAllByTitle("Set up domain")).toHaveLength(1);
    // connect app for verified.com only
    expect(screen.getAllByTitle("Connect app")).toHaveLength(1);
    // both rows have a delete button
    expect(screen.getAllByTitle("Delete domain")).toHaveLength(2);
  });

  it("opens the setup dialog in connect mode for a verified domain", async () => {
    setupGuide.current = {
      applications: [{ domain: "verified.com", apiBaseUrl: "https://dev-blocksapi.verified.com" }],
    };
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getByTitle("Connect app"));
    const dialog = screen.getByTestId("setup-dialog");
    expect(dialog.getAttribute("data-domain")).toBe("verified.com");
    expect(dialog.getAttribute("data-api")).toBe("https://dev-blocksapi.verified.com");
  });

  it("shows the API base URL only once a domain is verified", () => {
    setupGuide.current = {
      applications: [
        { domain: "verified.com", apiBaseUrl: "https://dev-blocksapi.verified.com" },
        { domain: "pending.com", apiBaseUrl: "https://dev-blocksapi.pending.com" },
      ],
    };
    render(<DomainTable data={domains} />);
    expect(screen.getByText("https://dev-blocksapi.verified.com")).toBeTruthy();
    expect(screen.queryByText("https://dev-blocksapi.pending.com")).toBeNull();
    expect(screen.getByText("Available after verification")).toBeTruthy();
  });

  it("does not badge the platform default domain", () => {
    setupGuide.current = {
      applications: [{ domain: "verified.com", apiBaseUrl: "x", isPlatformDomain: true }],
    };
    render(<DomainTable data={domains} />);
    expect(screen.queryByText("Default")).toBeNull();
  });

  it("opens the edit dialog when configure is clicked", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getByTitle("Configure domain"));
    expect(screen.getByTestId("domain-form").getAttribute("data-open")).toBe("true");
  });

  it("opens the setup dialog with the resolved domain", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getByTitle("Set up domain"));
    expect(screen.getByTestId("setup-dialog").getAttribute("data-open")).toBe("true");
    expect(screen.getByTestId("setup-dialog").getAttribute("data-domain")).toBe("pending.com");
  });

  it("deletes a domain after confirmation and shows a success toast", async () => {
    mutateAsync.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(mutateAsync).toHaveBeenCalledWith(
        expect.objectContaining({ action: 2, applicationDomain: "verified.com" }),
      ),
    );
    expect(showSuccessToast).toHaveBeenCalled();
  });

  it("keeps the shared API host unless the option is ticked", async () => {
    mutateAsync.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(mutateAsync).toHaveBeenCalledWith(
        expect.objectContaining({ deleteSharedApiHost: false }),
      ),
    );
  });

  it("removes the shared API host when the option is ticked", async () => {
    mutateAsync.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(mutateAsync).toHaveBeenCalledWith(
        expect.objectContaining({ deleteSharedApiHost: true }),
      ),
    );
  });

  it("names the shared API host and who it affects", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    expect(
      await screen.findByText((content) =>
        content.includes("blocksapi.verified.com serves the API for"),
      ),
    ).toBeTruthy();
    expect(screen.getByText(/other projects you may not be able to see/)).toBeTruthy();
  });

  it("states that the certificate is removed rather than asking", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    expect(await screen.findByText(/SSL certificate are removed from the proxy/)).toBeTruthy();
  });

  it("does not offer the shared API host option for an unverified domain", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    // Second row is pending.com — nothing was ever put on the proxy for it.
    await user.click(screen.getAllByTitle("Delete domain")[1]);
    await screen.findByRole("button", { name: "Delete" });
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("does not offer the shared API host option for a platform-hosted domain", async () => {
    const user = userEvent.setup();
    const platform = [
      { domain: "https://xyz.slsblx.com", isDomainVerified: true, cookieDomain: "slsblx.com" },
    ] as unknown as IDomain[];
    render(<DomainTable data={platform} />);
    await user.click(screen.getByTitle("Delete domain"));
    await screen.findByRole("button", { name: "Delete" });
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("resets the shared API host choice between domains", async () => {
    mutateAsync.mockResolvedValue({ isSuccess: true });
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);

    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: "Delete" }));

    // A box ticked for one domain must not carry over to the next one deleted.
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    expect((await screen.findByRole("checkbox")).getAttribute("data-state")).toBe("unchecked");
  });

  it("shows an error toast when deletion returns a failure", async () => {
    mutateAsync.mockResolvedValueOnce({ isSuccess: false, errors: { general: "no" } });
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("button", { name: "Delete" }));
    await waitFor(() => expect(showErrorToast).toHaveBeenCalled());
  });

  describe("refused while a repository uses the domain (#330 G1, G2)", () => {
    const inUse =
      "https://verified.com is a custom domain of org/app. Deleting it removes its proxy site and certificate, so that app would go offline. Remove it from the repository first, then delete it here.";

    const deleteFirstDomain = async (user: ReturnType<typeof userEvent.setup>) => {
      await user.click(screen.getAllByTitle("Delete domain")[0]);
      await user.click(await screen.findByRole("button", { name: "Delete" }));
    };

    it("H10: opens 'Can't delete this domain' with the server's message instead of a toast", async () => {
      mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        errors: { domain_used_by_repository: inUse },
      });
      const user = userEvent.setup();
      render(<DomainTable data={domains} />);

      await deleteFirstDomain(user);

      const dialog = await screen.findByRole("alertdialog");
      expect(within(dialog).getByText("Can't delete this domain")).toBeTruthy();
      expect(within(dialog).getByText(inUse)).toBeTruthy();
      expect(dialog.getAttribute("aria-labelledby")).toBeTruthy();
      expect(dialog.getAttribute("aria-describedby")).toBeTruthy();
      expect(within(dialog).getByRole("button", { name: "Close" })).toBeTruthy();
      expect(within(dialog).getByRole("button", { name: "Go to Repositories" })).toBeTruthy();
      // The delete confirmation closed as before, and no toast was shown.
      expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
      expect(showErrorToast).not.toHaveBeenCalled();
      expect(showSuccessToast).not.toHaveBeenCalled();
    });

    it("H12: 'Go to Repositories' closes the dialog and scrolls the Repositories section into view", async () => {
      const section = document.createElement("section");
      section.id = "repositories";
      document.body.appendChild(section);
      const scrollIntoView = vi.fn();
      section.scrollIntoView = scrollIntoView;
      mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        errors: { domain_used_by_repository: inUse },
      });
      const user = userEvent.setup();
      render(<DomainTable data={domains} />);
      await deleteFirstDomain(user);

      await user.click(await screen.findByRole("button", { name: "Go to Repositories" }));

      await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull());
      await waitFor(() =>
        expect(scrollIntoView).toHaveBeenCalledWith({ behavior: "smooth", block: "start" }),
      );
      section.remove();
    });

    it("Close returns focus to the Domains table", async () => {
      mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        errors: { domain_used_by_repository: inUse },
      });
      const user = userEvent.setup();
      render(<DomainTable data={domains} />);
      await deleteFirstDomain(user);

      await user.click(await screen.findByRole("button", { name: "Close" }));

      await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull());
      await waitFor(() => expect(document.activeElement?.querySelector("table")).toBeTruthy());
    });

    it("G2: a failed usage check keeps today's error toast and opens no dialog", async () => {
      const errors = {
        domain_usage_check_failed:
          "Couldn't check whether a repository uses this domain. Try again.",
      };
      mutateAsync.mockResolvedValueOnce({ isSuccess: false, errors });
      const user = userEvent.setup();
      render(<DomainTable data={domains} />);

      await deleteFirstDomain(user);

      await waitFor(() => expect(showErrorToast).toHaveBeenCalledWith({ errors }));
      expect(screen.queryByRole("alertdialog")).toBeNull();
    });

    it("C14: a domain of another project keeps today's error toast", async () => {
      const errors = {
        domain_in_use: "The domain verified.com is already used by another project",
      };
      mutateAsync.mockResolvedValueOnce({ isSuccess: false, errors });
      const user = userEvent.setup();
      render(<DomainTable data={domains} />);

      await deleteFirstDomain(user);

      await waitFor(() => expect(showErrorToast).toHaveBeenCalledWith({ errors }));
      expect(screen.queryByRole("alertdialog")).toBeNull();
    });
  });

  it("shows an error toast when deletion throws", async () => {
    mutateAsync.mockRejectedValueOnce(new Error("boom"));
    const user = userEvent.setup();
    render(<DomainTable data={domains} />);
    await user.click(screen.getAllByTitle("Delete domain")[0]);
    await user.click(await screen.findByRole("button", { name: "Delete" }));
    await waitFor(() =>
      expect(showErrorToast).toHaveBeenCalledWith({ errors: "Failed to delete domain" }),
    );
  });
});

// ─── Pagination (#471) ────────────────────────────────────────────────────────

const manyDomains = (count: number) =>
  Array.from({ length: count }, (_item, index) => ({
    domain: `domain-${index + 1}.com`,
    isDomainVerified: false,
    cookieDomain: `.domain-${index + 1}.com`,
  })) as unknown as IDomain[];

const names = (count: number, from = 1) =>
  Array.from({ length: count }, (_item, index) => `domain-${from + index}.com`);

/** The first cell of every rendered body row — the domain column. */
const visibleDomains = () =>
  Array.from(document.querySelectorAll("tbody tr")).map(
    (row) => row.querySelector("td")?.textContent?.trim() ?? "",
  );

/** The pagination landmark. Asserting on it also proves the control is labelled. */
const paginationNav = () => screen.getByRole("navigation", { name: /pagination/i });

const pageIndicator = () => within(paginationNav()).getByText(/^Page \d+ of \d+$/);

/** The four navigation buttons, in the order the shared control renders them.
 *  They are icon-only and carry no accessible name, so position is the only handle;
 *  the length assertion makes a change in the shared control fail here loudly rather
 *  than quietly clicking the wrong button. */
const navButtons = () => {
  const buttons = within(paginationNav()).getAllByRole("button") as HTMLButtonElement[];
  expect(buttons).toHaveLength(4);
  const [first, previous, next, last] = buttons;
  return { first, previous, next, last };
};

describe("DomainTable pagination", () => {
  beforeEach(() => vi.clearAllMocks());

  it("renders only the first five of twelve domains", () => {
    render(<DomainTable data={manyDomains(12)} />);
    expect(visibleDomains()).toEqual(names(5));
    expect(pageIndicator().textContent).toBe("Page 1 of 3");
  });

  it("moves to the next page", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={manyDomains(12)} />);
    await user.click(navButtons().next);
    expect(visibleDomains()).toEqual(names(5, 6));
    expect(pageIndicator().textContent).toBe("Page 2 of 3");
  });

  it("resets pagination on search and restores page one when cleared", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={manyDomains(12)} />);
    await user.click(navButtons().next);
    expect(pageIndicator().textContent).toBe("Page 2 of 3");

    const input = screen.getByPlaceholderText("Search domains...");
    await user.type(input, "DOMAIN-12");
    await waitFor(() => expect(visibleDomains()).toEqual(["domain-12.com"]));
    expect(pageIndicator().textContent).toBe("Page 1 of 1");

    const clearButton = within(input.parentElement as HTMLElement).getByRole("button");
    await user.click(clearButton);
    await waitFor(() => expect(visibleDomains()).toEqual(names(5)));
    expect(pageIndicator().textContent).toBe("Page 1 of 3");
  });

  it("jumps to the last page, back one, and home again", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={manyDomains(12)} />);

    await user.click(navButtons().last);
    expect(visibleDomains()).toEqual(names(2, 11));
    expect(pageIndicator().textContent).toBe("Page 3 of 3");

    await user.click(navButtons().previous);
    expect(visibleDomains()).toEqual(names(5, 6));

    await user.click(navButtons().first);
    expect(visibleDomains()).toEqual(names(5));
    expect(pageIndicator().textContent).toBe("Page 1 of 3");
  });

  it("cannot go back from the first page", () => {
    render(<DomainTable data={manyDomains(12)} />);
    const { first, previous } = navButtons();
    expect(first.disabled).toBe(true);
    expect(previous.disabled).toBe(true);
  });

  it("keeps exactly five domains on a single page", () => {
    render(<DomainTable data={manyDomains(5)} />);
    expect(visibleDomains()).toEqual(names(5));
    expect(pageIndicator().textContent).toBe("Page 1 of 1");
    const { next, last } = navButtons();
    expect(next.disabled).toBe(true);
    expect(last.disabled).toBe(true);
  });

  it("still shows a single-page control for fewer than five domains", () => {
    // A `data.length >= 5` gate would hide the control here and pass every other case.
    render(<DomainTable data={manyDomains(3)} />);
    expect(visibleDomains()).toEqual(names(3));
    expect(pageIndicator().textContent).toBe("Page 1 of 1");
    const { next, last } = navButtons();
    expect(next.disabled).toBe(true);
    expect(last.disabled).toBe(true);
  });

  it("renders no pagination control at all when there are no domains", () => {
    render(<DomainTable data={[]} />);
    expect(screen.getByText("No domains configured yet.")).toBeTruthy();
    // Never "Page 1 of 1" over an empty state.
    expect(screen.queryByRole("navigation", { name: /pagination/i })).toBeNull();
  });

  it("clamps to the last page that still exists when the data shrinks", async () => {
    const user = userEvent.setup();
    const { rerender } = render(<DomainTable data={manyDomains(12)} />);
    await user.click(navButtons().last);
    expect(pageIndicator().textContent).toBe("Page 3 of 3");

    rerender(<DomainTable data={manyDomains(6)} />);

    // TanStack queues its auto-reset in a microtask; flush it (and the render it
    // would cause) so this assertion can actually see a page that moved.
    await act(async () => {});

    // Neither "Page 1 of 2" (an auto-reset to the start) nor "Page 3 of 2" (no clamp,
    // blank body). Asserting only that rows render would accept the first of those.
    expect(pageIndicator().textContent).toBe("Page 2 of 2");
    expect(visibleDomains()).toEqual(names(1, 6));
  });

  it("keeps the current page when a refetch replaces the data", async () => {
    const user = userEvent.setup();
    const { rerender } = render(<DomainTable data={manyDomains(12)} />);
    await user.click(navButtons().next);
    expect(pageIndicator().textContent).toBe("Page 2 of 3");

    // A background refetch hands down an equal but brand-new array. Nothing the reader
    // is looking at has changed, so the page must not move under them.
    rerender(<DomainTable data={manyDomains(12)} />);

    // TanStack queues its auto-reset in a microtask; flush it (and the render it
    // would cause) so this assertion can actually see a page that moved.
    await act(async () => {});

    expect(pageIndicator().textContent).toBe("Page 2 of 3");
    expect(visibleDomains()).toEqual(names(5, 6));
  });

  it("offers no rows-per-page selector", () => {
    render(<DomainTable data={manyDomains(12)} />);
    expect(screen.queryByText("Rows per page")).toBeNull();
    expect(screen.queryByRole("combobox")).toBeNull();
  });

  it("fires a row action for the row shown on page two", async () => {
    const user = userEvent.setup();
    render(<DomainTable data={manyDomains(12)} />);
    await user.click(navButtons().next);
    // First visible row on page 2 is the sixth domain — an action wired to the raw
    // data array instead of the row model would open the first one.
    await user.click(screen.getAllByTitle("Set up domain")[0]);
    expect(screen.getByTestId("setup-dialog").getAttribute("data-domain")).toBe("domain-6.com");
  });
});

// ─── Certificates (#340) ──────────────────────────────────────────────────────

const verifiedDomains = (count: number) =>
  Array.from({ length: count }, (_item, index) => ({
    domain: `domain-${index + 1}.com`,
    isDomainVerified: true,
    domainType: "Custom",
    cookieDomain: `.domain-${index + 1}.com`,
  })) as unknown as IDomain[];

const certificateItem = (
  domain: string,
  state: IDomainCertificateItem["state"] = "valid",
): IDomainCertificateItem => {
  const certificate = {
    host: domain,
    state,
    problem: null,
    expiresAt: "2027-02-21T03:12:00Z",
    daysRemaining: state === "expiring" ? 3 : 73,
    issuer: "Let's Encrypt",
    servedFor: null,
    checkedAt: "2026-12-10T11:48:00Z",
  };
  return {
    domain,
    state,
    domainCertificate: certificate,
    apiCertificate: { ...certificate, host: `blocksapi.${domain}`, state: "valid" },
  };
};

const ready = (items: IDomainCertificateItem[]): CertificatesView => ({
  status: "ready",
  byDomain: new Map(items.map((item) => [item.domain, item])),
});

const locks = () => screen.queryAllByRole("button", { name: /^Certificates for / });

describe("DomainTable certificates", () => {
  beforeEach(() => vi.clearAllMocks());

  it("puts a lock after each verified custom domain the answer covers (H4, C1)", () => {
    const data = [
      ...verifiedDomains(1),
      { domain: "pending.com", isDomainVerified: false, domainType: "Custom" },
      { domain: "x.seliseblocks.com", isDomainVerified: true, domainType: "PlatformSubdomain" },
      { domain: "new.com", isDomainVerified: true, domainType: "Custom" },
    ] as unknown as IDomain[];

    render(
      <DomainTable
        data={data}
        certificates={ready([certificateItem("domain-1.com", "expiring")])}
      />,
    );

    expect(locks().map((lock) => lock.getAttribute("aria-label"))).toEqual([
      "Certificates for domain-1.com: domain certificate expires in 3 days. Show details",
    ]);
    expect(visibleDomains()[0]).toBe("domain-1.com");
  });

  it("shows nothing while there is nothing to check", () => {
    render(<DomainTable data={verifiedDomains(2)} />);
    expect(locks()).toHaveLength(0);
    expect(screen.queryByTestId("certificate-lock-pending")).toBeNull();
  });

  it("shows a spinner on the expected rows while the first answer is pending (C12)", () => {
    render(
      <DomainTable
        data={[...verifiedDomains(2), ...domains]}
        certificates={{ status: "pending" }}
      />,
    );
    expect(screen.getAllByTestId("certificate-lock-pending")).toHaveLength(3);
    expect(visibleDomains()).toHaveLength(4);
  });

  it("shows grey locks and keeps the table when the certificates could not be loaded (C13)", () => {
    render(<DomainTable data={verifiedDomains(2)} certificates={{ status: "error" }} />);
    expect(locks()).toHaveLength(2);
    expect(locks()[0].getAttribute("aria-label")).toBe(
      "Certificates for domain-1.com: couldn't check the certificates right now. Show details",
    );
    expect(visibleDomains()).toEqual(["domain-1.com", "domain-2.com"]);
  });

  it("keeps one certificate popover open at a time", async () => {
    const user = userEvent.setup();
    const data = verifiedDomains(2);
    render(
      <DomainTable
        data={data}
        certificates={ready(data.map((domain) => certificateItem(domain.domain)))}
      />,
    );

    await user.click(locks()[0]);
    expect(screen.getByRole("dialog", { name: "Certificates for domain-1.com" })).toBeTruthy();
    await user.click(locks()[1]);

    await waitFor(() =>
      expect(
        screen.getAllByRole("dialog").map((dialog) => dialog.getAttribute("aria-label")),
      ).toEqual(["Certificates for domain-2.com"]),
    );
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  describe("pill handle (H9)", () => {
    const data = verifiedDomains(12);
    const view = ready(data.map((domain) => certificateItem(domain.domain)));

    it("locates a row on this page, on another page, or hidden by the search", async () => {
      const user = userEvent.setup();
      const ref = createRef<DomainTableHandle>();
      render(<DomainTable ref={ref} data={data} certificates={view} />);

      expect(ref.current?.locate("domain-2.com")).toEqual({ page: 1, isOnCurrentPage: true });
      expect(ref.current?.locate("domain-7.com")).toEqual({ page: 2, isOnCurrentPage: false });
      expect(ref.current?.locate("missing.com")).toBeNull();

      await user.type(screen.getByPlaceholderText("Search domains..."), "domain-1");
      await waitFor(() =>
        expect(visibleDomains()).toEqual([
          "domain-1.com",
          "domain-10.com",
          "domain-11.com",
          "domain-12.com",
        ]),
      );

      expect(ref.current?.locate("domain-12.com")).toEqual({ page: 1, isOnCurrentPage: true });
      expect(ref.current?.locate("domain-7.com")).toEqual({ page: 2, isOnCurrentPage: false });
    });

    it("moves to the row's page and opens its popover", async () => {
      const ref = createRef<DomainTableHandle>();
      render(<DomainTable ref={ref} data={data} certificates={view} />);

      act(() => ref.current?.show("domain-7.com"));

      await waitFor(() => expect(pageIndicator().textContent).toBe("Page 2 of 3"));
      expect(screen.getByRole("dialog", { name: "Certificates for domain-7.com" })).toBeTruthy();
    });

    it("clears a search that hides the row first", async () => {
      const user = userEvent.setup();
      const ref = createRef<DomainTableHandle>();
      render(<DomainTable ref={ref} data={data} certificates={view} />);
      const search = screen.getByPlaceholderText("Search domains...") as HTMLInputElement;
      await user.type(search, "domain-1");
      await waitFor(() => expect(visibleDomains()).toHaveLength(4));

      act(() => ref.current?.show("domain-12.com"));
      await waitFor(() =>
        expect(screen.getByRole("dialog", { name: "Certificates for domain-12.com" })).toBeTruthy(),
      );
      expect(search.value).toBe("domain-1");

      act(() => ref.current?.show("domain-7.com"));

      await waitFor(() => expect(search.value).toBe(""));
      await waitFor(() => expect(pageIndicator().textContent).toBe("Page 2 of 3"));
      expect(screen.getByRole("dialog", { name: "Certificates for domain-7.com" })).toBeTruthy();
    });

    it("ignores a domain that is no longer on the project", () => {
      const ref = createRef<DomainTableHandle>();
      render(<DomainTable ref={ref} data={data} certificates={view} />);
      act(() => ref.current?.show("missing.com"));
      expect(screen.queryByRole("dialog")).toBeNull();
    });
  });

  it("without Set up domains: no delete, configure or set-up buttons (SPEC37 Appendix B)", () => {
    render(
      <FeatureAccessContext.Provider value={memberWith(["secrets::view"])}>
        <DomainTable data={domains} />
      </FeatureAccessContext.Provider>,
    );
    expect(screen.queryAllByTitle("Delete domain")).toHaveLength(0);
    expect(screen.queryAllByRole("button", { name: "Configure domain" })).toHaveLength(0);
    expect(screen.queryAllByRole("button", { name: "Set up domain" })).toHaveLength(0);
  });

  it("with Set up domains the buttons are there", () => {
    render(
      <FeatureAccessContext.Provider value={memberWith(["overview::domains"])}>
        <DomainTable data={domains} />
      </FeatureAccessContext.Provider>,
    );
    expect(screen.getAllByTitle("Delete domain").length).toBeGreaterThan(0);
  });
});
