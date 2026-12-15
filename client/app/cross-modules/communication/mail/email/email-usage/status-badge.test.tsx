import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { StatusBadge } from "./status-badge";
import { MailStatus } from "@blocks-communication/mail/models/email";

describe("StatusBadge", () => {
  it("renders a success badge for delivered mail", () => {
    render(<StatusBadge status={MailStatus.Delivered} />);
    expect(screen.getByText("Delivered")).toBeTruthy();
  });

  it("renders an error badge for bounced, complained and rejected mail", () => {
    for (const status of [MailStatus.Bounced, MailStatus.Complained, MailStatus.Rejected]) {
      const { unmount } = render(<StatusBadge status={status} />);
      expect(screen.getByText(status)).toBeTruthy();
      unmount();
    }
  });

  it("renders a Failed attempt as an error badge labelled Failed (H14)", () => {
    render(<StatusBadge status={MailStatus.Failed} />);
    const badge = screen.getByText("Failed");
    expect(badge.className).toContain("bg-red-100");
    expect(badge.className).toContain("text-red-800");
  });

  it("lets a longer label grow and wrap instead of clipping it (C14)", () => {
    for (const status of Object.values(MailStatus)) {
      const { unmount } = render(<StatusBadge status={status} />);
      const badge = screen.getByText(status);
      expect(badge.className).toContain("min-w-24");
      expect(badge.className).not.toContain("whitespace-nowrap");
      expect(badge.className.split(/\s+/)).not.toContain("w-24");
      unmount();
    }
  });

  it("has English texts for the two new keys (C14)", async () => {
    const texts = (await import("@/i18n/os.communication.mail.en.json")).default as Record<
      string,
      string
    >;
    expect(texts["MAIL_STATUS.FAILED"]).toBe("Failed");
    expect(texts["EMAIL_USAGE_DETAILS.FAILURE_CODE"]).toBe("Failure code");
  });

  it("renders a secondary badge for received mail", () => {
    render(<StatusBadge status={MailStatus.Received} />);
    expect(screen.getByText("Received")).toBeTruthy();
  });

  it("falls back to the info variant for an unknown status", () => {
    render(<StatusBadge status="Queued" />);
    expect(screen.getByText("Queued")).toBeTruthy();
  });
});
