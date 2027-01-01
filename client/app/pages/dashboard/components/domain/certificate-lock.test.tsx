import { act, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { IDomainCertificate, IDomainCertificateItem } from "@/models/domain-certificate.model";

const { mutate, recheck, copyText } = vi.hoisted(() => ({
  mutate: vi.fn(),
  recheck: { isPending: false },
  copyText: vi.fn(),
}));

vi.mock("@/hooks/use-domain-certificates", () => ({
  useRecheckDomainCertificates: () => ({ mutate, isPending: recheck.isPending }),
}));
vi.mock("@/hooks/use-domain-setup", () => ({
  useProjectTenantId: () => ({ isInitialized: true, tenantId: "PROJECT-1" }),
}));
vi.mock("../onboard/copy-text", () => ({ copyText }));

import { CertificateLock, CertificateLockPending } from "./certificate-lock";

const cert = (host: string, overrides: Partial<IDomainCertificate> = {}): IDomainCertificate => ({
  host,
  state: "valid",
  problem: null,
  expiresAt: "2027-02-21T03:12:00Z",
  daysRemaining: 73,
  issuer: "Let's Encrypt",
  servedFor: null,
  checkedAt: new Date(Date.now() - 4 * 60 * 1000).toISOString(),
  ...overrides,
});

const item = (
  domainCertificate: IDomainCertificate,
  apiCertificate: IDomainCertificate,
  state: IDomainCertificateItem["state"],
): IDomainCertificateItem => ({
  domain: "https://app.townsquare11.com",
  state,
  domainCertificate,
  apiCertificate,
});

const expiring = item(
  cert("app.townsquare11.com", {
    state: "expiring",
    daysRemaining: 4,
    expiresAt: "2026-12-14T06:40:00Z",
  }),
  cert("blocksapi.townsquare11.com"),
  "expiring",
);

const Harness = ({ value }: { value: IDomainCertificateItem | undefined }) => {
  const [open, setOpen] = useState(false);
  return (
    <CertificateLock
      domain="https://app.townsquare11.com"
      item={value}
      open={open}
      onOpenChange={setOpen}
    />
  );
};

const openLock = async (name: RegExp) => {
  await userEvent.click(screen.getByRole("button", { name }));
  return screen.getByRole("dialog");
};

describe("CertificateLock", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    recheck.isPending = false;
  });

  it("is a grey lock named after the domain and both valid certificates (H4)", () => {
    render(
      <Harness
        value={item(cert("app.townsquare11.com"), cert("blocksapi.townsquare11.com"), "valid")}
      />,
    );

    const lock = screen.getByRole("button", {
      name: "Certificates for app.townsquare11.com: both valid. Show details",
    });
    expect(lock.dataset.tone).toBe("grey");
    expect(lock.className).toContain("text-muted-foreground");
    expect(lock.className).toContain("h-8 w-8");
  });

  it.each([
    ["expiring", "amber", "bg-warning-100"],
    ["expired", "red", "bg-red-100"],
    ["invalid", "red", "bg-red-100"],
    ["unknown", "grey", "text-muted-foreground"],
  ] as const)("tints the lock for %s (§4)", (state, tone, className) => {
    render(
      <Harness
        value={item(
          cert("app.townsquare11.com", { state }),
          cert("blocksapi.townsquare11.com"),
          state,
        )}
      />,
    );
    const lock = screen.getByRole("button", { name: /^Certificates for app\.townsquare11\.com/ });
    expect(lock.dataset.tone).toBe(tone);
    expect(lock.className).toContain(className);
  });

  it("opens a popover with both certificates, the note and the facts (H5)", async () => {
    render(<Harness value={expiring} />);

    const dialog = await openLock(/domain certificate expires in 4 days/);

    expect(dialog.getAttribute("aria-label")).toBe("Certificates for app.townsquare11.com");
    const blocks = within(dialog).getAllByTestId("certificate-block");
    expect(blocks).toHaveLength(2);
    expect(within(blocks[0]).getByText("Domain certificate")).toBeTruthy();
    expect(within(blocks[0]).getByText("Expires in 4 days")).toBeTruthy();
    expect(within(blocks[0]).getByText("Dec 14, 2026, 06:40 UTC")).toBeTruthy();
    expect(within(blocks[0]).getByText("Let's Encrypt")).toBeTruthy();
    expect(within(blocks[1]).getByText("API domain certificate")).toBeTruthy();
    expect(within(blocks[1]).getByText("Valid")).toBeTruthy();
    expect(within(blocks[1]).getByText("Automatic")).toBeTruthy();
    expect(within(dialog).getByTestId("certificate-note").textContent).toBe(
      "The domain certificate should have renewed automatically. Contact Blocks support so we can renew it before Dec 14, 2026.",
    );
    expect(within(dialog).getByText("Checked 4 minutes ago")).toBeTruthy();
  });

  it("shows no note while everything is valid", async () => {
    render(
      <Harness
        value={item(cert("app.townsquare11.com"), cert("blocksapi.townsquare11.com"), "valid")}
      />,
    );
    const dialog = await openLock(/both valid/);
    expect(within(dialog).queryByTestId("certificate-note")).toBeNull();
  });

  it("names what the certificate is served for, and why a check failed (C9, C10)", async () => {
    render(
      <Harness
        value={item(
          cert("app.townsquare11.com", {
            state: "invalid",
            problem: "name_mismatch",
            servedFor: ["*.slsblx.com", "slsblx.com"],
          }),
          cert("blocksapi.townsquare11.com", {
            state: "unknown",
            problem: "timeout",
            expiresAt: null,
            issuer: null,
          }),
          "invalid",
        )}
      />,
    );
    const dialog = await openLock(/isn't valid/);

    expect(within(dialog).getByText("*.slsblx.com, slsblx.com")).toBeTruthy();
    expect(within(dialog).getByText("Couldn't check")).toBeTruthy();
    expect(within(dialog).getByText("No answer within 5 seconds")).toBeTruthy();
  });

  it("labels an expired certificate's date 'Expired'", async () => {
    render(
      <Harness
        value={item(
          cert("app.townsquare11.com"),
          cert("blocksapi.townsquare11.com", {
            state: "expired",
            daysRemaining: -8,
            expiresAt: "2026-12-02T14:27:00Z",
          }),
          "expired",
        )}
      />,
    );
    const dialog = await openLock(/API domain certificate expired/);
    const api = within(dialog).getAllByTestId("certificate-block")[1];
    expect(within(api).getAllByText("Expired")).toHaveLength(2);
    expect(within(api).getByText("Dec 2, 2026, 14:27 UTC")).toBeTruthy();
  });

  it("draws the icon of an expired certificate in both reds, a lighter one for the dark theme (os#614)", async () => {
    render(
      <Harness
        value={item(
          cert("app.townsquare11.com"),
          cert("blocksapi.townsquare11.com", {
            state: "expired",
            daysRemaining: -8,
            expiresAt: "2026-12-02T14:27:00Z",
          }),
          "expired",
        )}
      />,
    );
    const dialog = await openLock(/API domain certificate expired/);
    const [domain, api] = within(dialog).getAllByTestId("certificate-block");
    const expiredIcon = api.querySelector("svg.lucide-circle-x");
    expect(expiredIcon?.getAttribute("class")).toContain("text-red-800");
    expect(expiredIcon?.getAttribute("class")).toContain("dark:text-red-400");
    expect(domain.querySelector("svg")?.getAttribute("class")).not.toContain("dark:text-red-400");
  });

  it("checks the domain again (H11)", async () => {
    render(<Harness value={expiring} />);
    const dialog = await openLock(/expires in 4 days/);

    await userEvent.click(within(dialog).getByRole("button", { name: "Check again" }));

    expect(mutate).toHaveBeenCalledWith("https://app.townsquare11.com");
  });

  it("says it is checking instead of offering Check again", async () => {
    recheck.isPending = true;
    render(<Harness value={expiring} />);
    const dialog = await openLock(/expires in 4 days/);

    expect(within(dialog).getByRole("status").textContent).toContain("Checking…");
    expect(within(dialog).queryByRole("button", { name: "Check again" })).toBeNull();
  });

  describe("Copy details (H12)", () => {
    afterEach(() => vi.useRealTimers());

    it("copies the project and both certificates, then says so for a moment", async () => {
      copyText.mockResolvedValue(true);
      render(<Harness value={expiring} />);
      const dialog = await openLock(/expires in 4 days/);

      vi.useFakeTimers({ shouldAdvanceTime: true });
      await userEvent.click(within(dialog).getByRole("button", { name: "Copy details" }));

      const text = copyText.mock.calls[0][0] as string;
      expect(text.split("\n")[0]).toBe("Project: PROJECT-1");
      expect(text).toContain(
        "app.townsquare11.com: domain certificate app.townsquare11.com expires in 4 days (Dec 14, 2026, 06:40 UTC), issued by Let's Encrypt.",
      );
      expect(within(dialog).getByRole("button", { name: "Details copied" })).toBeTruthy();

      await act(() => vi.advanceTimersByTimeAsync(1600));
      expect(within(dialog).getByRole("button", { name: "Copy details" })).toBeTruthy();
    });

    it("keeps the label when the copy fails", async () => {
      copyText.mockResolvedValue(false);
      render(<Harness value={expiring} />);
      const dialog = await openLock(/expires in 4 days/);

      await userEvent.click(within(dialog).getByRole("button", { name: "Copy details" }));

      expect(within(dialog).getByRole("button", { name: "Copy details" })).toBeTruthy();
    });
  });

  it("is a grey lock with one plain sentence when the certificates could not be loaded (C13)", async () => {
    render(<Harness value={undefined} />);

    const lock = screen.getByRole("button", {
      name: "Certificates for app.townsquare11.com: couldn't check the certificates right now. Show details",
    });
    expect(lock.dataset.tone).toBe("grey");
    await userEvent.click(lock);
    expect(
      within(screen.getByRole("dialog")).getByText("Couldn't check the certificates right now."),
    ).toBeTruthy();
  });
});

describe("CertificateLockPending", () => {
  it("is a decorative spinner that stops for reduced motion", () => {
    render(<CertificateLockPending />);
    const spinner = screen.getByTestId("certificate-lock-pending");
    expect(spinner.getAttribute("aria-hidden")).toBe("true");
    expect(spinner.getAttribute("class")).toContain("motion-reduce:animate-none");
  });
});
