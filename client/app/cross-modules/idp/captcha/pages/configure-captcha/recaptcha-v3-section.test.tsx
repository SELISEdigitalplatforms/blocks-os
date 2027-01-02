import { fireEvent, render, screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ICaptchaV3Config } from "../../models/captcha-v3";

const h = vi.hoisted(() => ({
  query: {
    data: undefined as unknown,
    isPending: false,
    isError: false,
    refetch: vi.fn(),
  },
}));

vi.mock("@/components/ui-kits/tooltip/tooltip", () => ({
  Tooltip: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipTrigger: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipContent: () => null,
}));
vi.mock("../../hooks/use-captcha-v3", () => ({
  useGetCaptchaV3Config: () => h.query,
}));
// The dialogs have their own tests; here they only need to give the triggers a Dialog context.
vi.mock("../../modals/recaptcha-v3", async () => {
  const { Dialog } = await import("@/components/ui-kits/dialog/dialog");
  const Wrapper = ({ children }: { children: React.ReactNode }) => <Dialog>{children}</Dialog>;
  return {
    ConfigureRecaptchaV3Modal: Wrapper,
    ToggleRecaptchaV3Modal: Wrapper,
    DeleteRecaptchaV3Modal: Wrapper,
  };
});

import { RecaptchaV3Section } from "./recaptcha-v3-section";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const NOTE =
  "reCAPTCHA v3 applies only to APIs that need a captcha under API Verification. Sign-in and account pages keep using the reCAPTCHA v2 or hCaptcha configuration.";
const NOT_USABLE =
  "reCAPTCHA v3 is on but cannot be used. Calls to APIs that need a captcha are refused. Check the site key, secret and threshold, or switch v3 off.";

const settings = (over: Partial<ICaptchaV3Config> = {}): ICaptchaV3Config => ({
  isEnable: false,
  captchaKey: "site-key-v3",
  threshold: 0.5,
  secretId: "sec-v3",
  secretStatus: "active",
  isUsable: true,
  captchaRuleCount: 2,
  ...over,
});

const given = (over: Partial<typeof h.query>) => {
  h.query = { data: undefined, isPending: false, isError: false, refetch: vi.fn(), ...over };
};

const renderSection = (grants?: string[]) =>
  render(
    grants ? (
      <WithGrants grants={grants}>
        <RecaptchaV3Section projectKey="tenant-1" />
      </WithGrants>
    ) : (
      <RecaptchaV3Section projectKey="tenant-1" />
    ),
  );

describe("RecaptchaV3Section", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    given({ data: null });
  });

  it("shows a skeleton while loading, with the heading and the note", () => {
    given({ isPending: true });
    renderSection();

    expect(screen.getByTestId("recaptcha-v3-loading")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "reCAPTCHA v3" })).toBeTruthy();
    expect(screen.getByText(NOTE)).toBeTruthy();
  });

  it("not set up: the note and one button to set it up", () => {
    renderSection();

    expect(screen.getByText(NOTE)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Set up reCAPTCHA v3" })).toBeTruthy();
    expect(screen.queryByText("On")).toBeNull();
    expect(screen.queryByText("Off")).toBeNull();
    expect(screen.queryByRole("button", { name: "Edit reCAPTCHA v3" })).toBeNull();
  });

  it("not set up, without the save right: 'Not set up' and no button", () => {
    renderSection(["captcha::view"]);

    expect(screen.getByText("Not set up")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Set up reCAPTCHA v3" })).toBeNull();
  });

  it("a load error shows a message and 'Try again', which reads again", () => {
    const refetch = vi.fn();
    given({ isError: true, refetch });
    renderSection();

    expect(screen.getByText("The reCAPTCHA v3 settings couldn't be loaded.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(refetch).toHaveBeenCalledTimes(1);
  });

  it("off: the Off badge, masked site key, configured secret and the threshold", () => {
    given({ data: settings({ threshold: 0.7 }) });
    renderSection();

    expect(screen.getByText("Off")).toBeTruthy();
    expect(screen.queryByText("site-key-v3")).toBeNull();
    expect(screen.getByText("0.7")).toBeTruthy();
    expect(screen.getByText("Threshold", { exact: false })).toBeTruthy();
    expect(screen.queryByText(NOT_USABLE)).toBeNull();
    expect(screen.getByRole("button", { name: "Enable reCAPTCHA v3" })).toBeTruthy();
  });

  it("a whole-number threshold keeps one decimal", () => {
    given({ data: settings({ threshold: 1 }) });
    renderSection();

    expect(screen.getByText("1.0")).toBeTruthy();
  });

  it("on and usable: the On badge and no warning", () => {
    given({ data: settings({ isEnable: true }) });
    renderSection();

    expect(screen.getByText("On")).toBeTruthy();
    expect(screen.queryByText(NOT_USABLE)).toBeNull();
    expect(screen.getByRole("button", { name: "Disable reCAPTCHA v3" })).toBeTruthy();
  });

  it("on but not usable: the On badge and the warning", () => {
    given({ data: settings({ isEnable: true, isUsable: false, secretStatus: "archived" }) });
    renderSection();

    expect(screen.getByText("On")).toBeTruthy();
    expect(screen.getByText(NOT_USABLE)).toBeTruthy();
  });

  it("off but not usable: no warning, because nothing is checked with v3", () => {
    given({ data: settings({ isUsable: false, secretStatus: "archived" }) });
    renderSection();

    expect(screen.queryByText(NOT_USABLE)).toBeNull();
  });

  it("an archived secret shows the same text as today's cards", () => {
    given({ data: settings({ secretStatus: "archived", isUsable: false }) });
    renderSection();

    expect(screen.getByText("Archived")).toBeTruthy();
  });

  it("a damaged row shows what it could read and 'Not set' for the rest", () => {
    given({
      data: settings({
        isEnable: true,
        isUsable: false,
        captchaKey: null,
        threshold: null,
        secretId: null,
        secretStatus: "none",
      }),
    });
    renderSection();

    expect(screen.getByText("On")).toBeTruthy();
    expect(screen.getAllByText("Not set")).toHaveLength(3);
  });

  it("view only: values and note, no set-up, edit, switch or delete action", () => {
    given({ data: settings() });
    renderSection(["captcha::view"]);

    expect(screen.getByText(NOTE)).toBeTruthy();
    expect(screen.getByText("0.5")).toBeTruthy();
    for (const name of ["Edit reCAPTCHA v3", "Enable reCAPTCHA v3", "Delete reCAPTCHA v3"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("manage brings edit and switch but not delete; delete brings delete only", () => {
    given({ data: settings() });
    const { unmount } = renderSection(["captcha::view", "captcha::manage"]);
    expect(screen.getByRole("button", { name: "Edit reCAPTCHA v3" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Enable reCAPTCHA v3" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Delete reCAPTCHA v3" })).toBeNull();
    unmount();

    renderSection(["captcha::view", "captcha::delete"]);
    expect(screen.getByRole("button", { name: "Delete reCAPTCHA v3" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Edit reCAPTCHA v3" })).toBeNull();
  });

  it("names every action with 'reCAPTCHA v3', never with the plain names of today's cards", () => {
    given({ data: settings() });
    renderSection();

    const region = screen.getByRole("region", { name: "reCAPTCHA v3" });
    for (const name of ["Edit", "Enable", "Disable", "Delete"]) {
      expect(within(region).queryByRole("button", { name, exact: true } as never)).toBeNull();
    }
    expect(within(region).getAllByRole("button").length).toBeGreaterThanOrEqual(3);
  });

  it("never loads a script from Google", () => {
    given({ data: settings({ isEnable: true }) });
    renderSection();

    const sources = Array.from(document.querySelectorAll("script")).map((s) => s.src);
    expect(sources.some((src) => /google|gstatic|recaptcha/i.test(src))).toBe(false);
  });
});
