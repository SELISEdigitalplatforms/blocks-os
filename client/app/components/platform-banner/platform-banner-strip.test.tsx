import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { PlatformBannerStrip } from "@/components/platform-banner/platform-banner-strip";
import { bannerVariantClasses } from "@/components/ui-kits/banner/banner";
import type { PlatformBannerType } from "@/components/platform-banner/platform-banner.types";

const details = { linkText: "", title: "Window", content: "Body", autoOpen: false };

const strip = (overrides: Partial<Parameters<typeof PlatformBannerStrip>[0]["banner"]> = {}) => ({
  type: "Info" as PlatformBannerType,
  message: "Maintenance on Saturday",
  isClosable: false,
  details: null,
  ...overrides,
});

describe("PlatformBannerStrip", () => {
  it.each([
    ["Info", "info"],
    ["Warning", "warning"],
    ["Critical", "destructive"],
    ["Success", "success"],
  ] as const)("colours a %s banner like the ui-kit %s banner, with an icon", (type, variant) => {
    const { container } = render(<PlatformBannerStrip banner={strip({ type })} />);
    const root = container.firstElementChild as HTMLElement;

    expect(root.dataset.bannerType).toBe(type);
    bannerVariantClasses[variant]
      .split(" ")
      .forEach((cls) => expect(root.classList).toContain(cls));
    expect(root.querySelector("svg")).not.toBeNull();
  });

  it("shows the message as text, with no link and no close button by default", () => {
    render(<PlatformBannerStrip banner={strip({ message: "<b>Down</b> soon" })} />);

    expect(screen.getByText("<b>Down</b> soon")).toBeTruthy();
    expect(screen.queryAllByRole("button")).toHaveLength(0);
  });

  it('shows "Learn more" when the details have no link text, and opens them', async () => {
    const onOpenDetails = vi.fn();
    render(<PlatformBannerStrip banner={strip({ details })} onOpenDetails={onOpenDetails} />);

    await userEvent.click(screen.getByRole("button", { name: "Learn more" }));

    expect(onOpenDetails).toHaveBeenCalledTimes(1);
  });

  it("uses the admin's own link text", () => {
    render(
      <PlatformBannerStrip
        banner={strip({ details: { ...details, linkText: "Read the plan" } })}
      />,
    );

    expect(screen.getByRole("button", { name: "Read the plan" })).toBeTruthy();
  });

  it("can be closed only when it is closable", async () => {
    const onClose = vi.fn();
    render(<PlatformBannerStrip banner={strip({ isClosable: true })} onClose={onClose} />);

    await userEvent.click(screen.getByRole("button", { name: "Close this notice" }));

    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("gives the close button a 44 × 44 px target on small screens and 36 × 36 px from sm (H13)", () => {
    render(<PlatformBannerStrip banner={strip({ isClosable: true })} onClose={vi.fn()} />);
    const close = screen.getByRole("button", { name: "Close this notice" });

    ["h-11", "w-11", "sm:h-9", "sm:w-9"].forEach((cls) => expect(close.classList).toContain(cls));
    expect(close.querySelector("svg")?.getAttribute("class")).toContain("h-[18px] w-[18px]");
  });
});
