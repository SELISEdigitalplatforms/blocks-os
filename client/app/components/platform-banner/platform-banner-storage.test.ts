import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  closedAtStorageKey,
  closedStorageKey,
  isBannerClosed,
  msUntilBannerReopens,
  openedStorageKey,
  rememberBannerAutoOpened,
  rememberBannerClosed,
  resetPlatformBannerPageView,
  wasBannerAutoOpened,
} from "@/components/platform-banner/platform-banner-storage";

const a1 = { id: "a1", version: 3 };

describe("platform banner storage", () => {
  beforeEach(() => {
    localStorage.clear();
    resetPlatformBannerPageView();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it("stores the closed version under platform-banner:closed:{id}", () => {
    expect(isBannerClosed(a1)).toBe(false);
    rememberBannerClosed(a1);

    expect(localStorage.getItem("platform-banner:closed:a1")).toBe("3");
    expect(closedStorageKey("a1")).toBe("platform-banner:closed:a1");
    expect(isBannerClosed(a1)).toBe(true);
  });

  it("reads records a previous page view stored, and lets a higher version show again", () => {
    localStorage.setItem("platform-banner:closed:a1", "3");
    localStorage.setItem("platform-banner:opened:a1", "3");

    expect(isBannerClosed(a1)).toBe(true);
    expect(wasBannerAutoOpened(a1)).toBe(true);
    expect(isBannerClosed({ id: "a1", version: 4 })).toBe(false);
    expect(wasBannerAutoOpened({ id: "a1", version: 4 })).toBe(false);
  });

  it("reopens a closed banner once its hours have passed", () => {
    const now = vi.spyOn(Date, "now").mockReturnValue(1_000_000);
    const banner = { ...a1, reopenAfterHours: 2 };
    expect(msUntilBannerReopens(banner)).toBe(0);
    rememberBannerClosed(banner);
    expect(localStorage.getItem(closedAtStorageKey("a1"))).toBe("1000000");
    expect(localStorage.getItem("platform-banner:closed:a1")).toBe("3");

    now.mockReturnValue(1_000_000 + 2 * 3_600_000 - 1);
    expect(isBannerClosed(banner)).toBe(true);
    expect(msUntilBannerReopens(banner)).toBe(1);
    now.mockReturnValue(1_000_000 + 2 * 3_600_000);
    expect(isBannerClosed(banner)).toBe(false);
    // Without hours, the same record keeps it closed.
    expect(isBannerClosed({ ...a1, reopenAfterHours: null })).toBe(true);
  });

  it("shows a banner with hours when the close has no usable time", () => {
    localStorage.setItem("platform-banner:closed:a1", "3");
    expect(isBannerClosed({ ...a1, reopenAfterHours: 24 })).toBe(false);
    localStorage.setItem("platform-banner:closed-at:a1", String(Date.now() + 60_000));
    expect(isBannerClosed({ ...a1, reopenAfterHours: 24 })).toBe(false);
  });

  it("stores the auto-opened version under platform-banner:opened:{id}", () => {
    rememberBannerAutoOpened({ id: "c3", version: 2 });

    expect(localStorage.getItem("platform-banner:opened:c3")).toBe("2");
    expect(openedStorageKey("c3")).toBe("platform-banner:opened:c3");
    expect(wasBannerAutoOpened({ id: "c3", version: 2 })).toBe(true);
    expect(isBannerClosed({ id: "c3", version: 2 })).toBe(false);
  });

  it("keeps the records for the page view when storage is blocked", () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new DOMException("blocked", "SecurityError");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new DOMException("blocked", "SecurityError");
    });

    expect(isBannerClosed(a1)).toBe(false);
    expect(() => rememberBannerClosed(a1)).not.toThrow();
    expect(() => rememberBannerAutoOpened(a1)).not.toThrow();
    expect(isBannerClosed(a1)).toBe(true);
    expect(wasBannerAutoOpened(a1)).toBe(true);
  });

  it("keeps the records for the page view when storage is full", () => {
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new DOMException("full", "QuotaExceededError");
    });

    rememberBannerClosed(a1);

    expect(localStorage.getItem("platform-banner:closed:a1")).toBeNull();
    expect(isBannerClosed(a1)).toBe(true);
  });
});
