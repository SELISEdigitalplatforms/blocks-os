import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IDomainCertificate, IDomainCertificateItem } from "@/models/domain-certificate.model";

const { copyText } = vi.hoisted(() => ({ copyText: vi.fn() }));
vi.mock("../onboard/copy-text", () => ({ copyText }));

import { CertificatesPill, type RowLocation } from "./certificates-pill";

const cert = (host: string, overrides: Partial<IDomainCertificate> = {}): IDomainCertificate => ({
  host,
  state: "valid",
  problem: null,
  expiresAt: "2027-02-21T03:12:00Z",
  daysRemaining: 73,
  issuer: "Let's Encrypt",
  servedFor: null,
  checkedAt: "2026-12-10T11:48:00Z",
  ...overrides,
});

const item = (
  domain: string,
  domainCertificate: IDomainCertificate,
  apiCertificate: IDomainCertificate,
  state: IDomainCertificateItem["state"],
): IDomainCertificateItem => ({ domain, state, domainCertificate, apiCertificate });

const townsquare = item(
  "https://app.townsquare11.com",
  cert("app.townsquare11.com", {
    state: "expiring",
    daysRemaining: 4,
    expiresAt: "2026-12-14T06:40:00Z",
  }),
  cert("blocksapi.townsquare11.com"),
  "expiring",
);
const clubmart = item(
  "https://shop.clubmart.io",
  cert("shop.clubmart.io"),
  cert("blocksapi.clubmart.io", {
    state: "expired",
    daysRemaining: -8,
    expiresAt: "2026-12-02T14:27:00Z",
  }),
  "expired",
);
const valid = item(
  "https://ok.example.com",
  cert("ok.example.com"),
  cert("blocksapi.example.com"),
  "valid",
);

const renderPill = (
  items: IDomainCertificateItem[],
  locate: (domain: string) => RowLocation | null = () => ({ page: 1, isOnCurrentPage: true }),
  onShow = vi.fn(),
) => {
  render(<CertificatesPill items={items} tenantId="PROJECT-1" locate={locate} onShow={onShow} />);
  return onShow;
};

describe("CertificatesPill", () => {
  beforeEach(() => vi.clearAllMocks());

  it("is not shown while nothing needs attention (H13)", () => {
    const { container } = render(
      <CertificatesPill items={[valid]} tenantId="P" locate={() => null} onShow={vi.fn()} />,
    );
    expect(container.innerHTML).toBe("");
  });

  it("counts one certificate in amber (H6)", () => {
    renderPill([townsquare, valid]);
    const pill = screen.getByRole("button", { name: "1 certificate needs attention" });
    expect(pill.dataset.tone).toBe("amber");
    expect(pill.className).toContain("bg-warning-100");
    expect(screen.getByTestId("certificates-pill-pulse").className).toContain(
      "[animation-iteration-count:3]",
    );
    expect(screen.getByTestId("certificates-pill-pulse").className).toContain(
      "motion-reduce:hidden",
    );
  });

  it("turns red once a certificate has expired (H7)", () => {
    renderPill([townsquare, clubmart]);
    const pill = screen.getByRole("button", { name: "2 certificates need attention" });
    expect(pill.dataset.tone).toBe("red");
    expect(pill.className).toContain("bg-red-100");
  });

  it("lists the certificates, expired first, with the support note (H8)", async () => {
    renderPill([townsquare, clubmart]);

    await userEvent.click(screen.getByRole("button", { name: "2 certificates need attention" }));

    const list = screen.getByRole("dialog", { name: "Certificates that need attention" });
    expect(within(list).getByText("2 certificates didn't renew automatically")).toBeTruthy();
    const rows = within(list).getAllByRole("listitem");
    expect(within(rows[0]).getByText("blocksapi.clubmart.io")).toBeTruthy();
    expect(within(rows[0]).getByText("API domain of shop.clubmart.io")).toBeTruthy();
    expect(within(rows[0]).getByText("Expired on Dec 2, 2026")).toBeTruthy();
    expect(within(rows[1]).getByText("app.townsquare11.com")).toBeTruthy();
    expect(within(rows[1]).getByText("Domain certificate")).toBeTruthy();
    expect(within(rows[1]).getByText("Expires in 4 days, on Dec 14, 2026")).toBeTruthy();
    expect(
      within(list).getByText(
        "They should have renewed automatically. Contact Blocks support so we can renew them.",
      ),
    ).toBeTruthy();
  });

  it("shows an expired row in both reds, a lighter one for the dark theme, and an expiring row in amber (os#614)", async () => {
    renderPill([townsquare, clubmart]);
    await userEvent.click(screen.getByRole("button", { name: "2 certificates need attention" }));

    const rows = within(
      screen.getByRole("dialog", { name: "Certificates that need attention" }),
    ).getAllByRole("listitem");
    const expired = within(rows[0]).getByText("Expired on Dec 2, 2026");
    expect(expired.className).toContain("text-red-800");
    expect(expired.className).toContain("dark:text-red-400");
    const expiredIcon = rows[0].querySelector("svg")?.getAttribute("class");
    expect(expiredIcon).toContain("text-red-800");
    expect(expiredIcon).toContain("dark:text-red-400");
    const expiring = within(rows[1]).getByText("Expires in 4 days, on Dec 14, 2026");
    expect(expiring.className).toContain("text-warning-700");
    expect(expiring.className).not.toContain("dark:");
  });

  it("uses the singular note for one certificate", async () => {
    renderPill([townsquare]);
    await userEvent.click(screen.getByRole("button", { name: "1 certificate needs attention" }));
    expect(screen.getByText("1 certificate didn't renew automatically")).toBeTruthy();
    expect(
      screen.getByText(
        "It should have renewed automatically. Contact Blocks support so we can renew it before it expires.",
      ),
    ).toBeTruthy();
  });

  it("names the page a row is on when it is not shown now (H9)", async () => {
    const locate = vi.fn((domain: string) =>
      domain === "https://shop.clubmart.io"
        ? { page: 2, isOnCurrentPage: false }
        : { page: 1, isOnCurrentPage: true },
    );
    renderPill([townsquare, clubmart], locate);

    await userEvent.click(screen.getByRole("button", { name: "2 certificates need attention" }));

    expect(
      screen.getByRole("button", { name: "Show on page 2: blocksapi.clubmart.io" }).textContent,
    ).toBe("Show on page 2");
    expect(screen.getByRole("button", { name: "Show: app.townsquare11.com" }).textContent).toBe(
      "Show",
    );
    expect(locate).toHaveBeenCalledWith("https://shop.clubmart.io");
  });

  it("closes and hands the row's domain over on Show (H9)", async () => {
    const onShow = renderPill([townsquare]);
    await userEvent.click(screen.getByRole("button", { name: "1 certificate needs attention" }));

    await userEvent.click(screen.getByRole("button", { name: "Show: app.townsquare11.com" }));

    expect(onShow).toHaveBeenCalledWith("https://app.townsquare11.com");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("returns focus to the pill when closed without Show", async () => {
    renderPill([townsquare]);
    const pill = screen.getByRole("button", { name: "1 certificate needs attention" });
    await userEvent.click(pill);

    await userEvent.keyboard("{Escape}");

    await waitFor(() => expect(document.activeElement).toBe(pill));
  });

  it("copies every listed certificate (H12)", async () => {
    copyText.mockResolvedValue(true);
    renderPill([townsquare, clubmart, valid]);
    await userEvent.click(screen.getByRole("button", { name: "2 certificates need attention" }));

    await userEvent.click(screen.getByRole("button", { name: "Copy details" }));

    const lines = (copyText.mock.calls[0][0] as string).split("\n");
    expect(lines).toHaveLength(3);
    expect(lines[0]).toBe("Project: PROJECT-1");
    expect(lines[1]).toContain("blocksapi.clubmart.io expired on Dec 2, 2026, 14:27 UTC");
    expect(lines[2]).toContain("app.townsquare11.com expires in 4 days");
  });
});
