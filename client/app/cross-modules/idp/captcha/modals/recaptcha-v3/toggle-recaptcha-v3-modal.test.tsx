import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import type { ICaptchaV3Config } from "../../models/captcha-v3";

const h = vi.hoisted(() => ({
  read: vi.fn(),
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("../../services/captcha-v3.service", () => ({
  captchaV3Service: { getCaptchaV3Config: () => h.read() },
}));
vi.mock("../../hooks/use-captcha-v3", () => ({
  captchaV3QueryKey: (projectKey: string) => ["captcha-config", "v3", projectKey],
  useSaveCaptchaV3Config: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

import { ToggleRecaptchaV3Modal } from "./toggle-recaptcha-v3-modal";

const settings = (over: Partial<ICaptchaV3Config> = {}): ICaptchaV3Config => ({
  isEnable: false,
  captchaKey: "site-key-v3",
  threshold: 0.6,
  secretId: "sec-v3",
  secretStatus: "active",
  isUsable: true,
  captchaRuleCount: 0,
  ...over,
});

const renderModal = (current: ICaptchaV3Config) =>
  render(
    <ToggleRecaptchaV3Modal projectKey="tenant-1" settings={current}>
      <DialogTrigger asChild>
        <button type="button">Switch</button>
      </DialogTrigger>
    </ToggleRecaptchaV3Modal>,
    { wrapper: createWrapper() },
  );

const yes = () => screen.getByRole("button", { name: "Yes" }) as HTMLButtonElement;

describe("ToggleRecaptchaV3Modal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue(settings({ isEnable: true }));
  });

  it("reads the settings again on opening and says how many APIs need a v3 token", async () => {
    h.read.mockResolvedValue(settings({ captchaRuleCount: 3 }));
    const user = userEvent.setup();
    renderModal(settings({ captchaRuleCount: 1 }));
    await user.click(screen.getByRole("button", { name: "Switch" }));

    expect(await screen.findByRole("heading", { name: "Enable reCAPTCHA v3?" })).toBeTruthy();
    expect(
      await screen.findByText(
        "3 APIs need a captcha. From the next call, their apps must send a reCAPTCHA v3 token. Update the apps first.",
      ),
    ).toBeTruthy();
    expect(h.read).toHaveBeenCalledTimes(1);
  });

  it("keeps confirm disabled until the answer arrives", async () => {
    let resolve: (value: ICaptchaV3Config) => void = () => undefined;
    h.read.mockReturnValue(new Promise<ICaptchaV3Config>((r) => (resolve = r)));
    const user = userEvent.setup();
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Switch" }));

    expect(await screen.findByText("Checking which APIs need a captcha…")).toBeTruthy();
    expect(yes().disabled).toBe(true);
    resolve(settings({ captchaRuleCount: 1 }));
    expect(
      await screen.findByText(
        "1 API needs a captcha. From the next call, its apps must send a reCAPTCHA v3 token. Update the apps first.",
      ),
    ).toBeTruthy();
    expect(yes().disabled).toBe(false);
  });

  it("switching off names the token of today's configuration; no API affected has its own text", async () => {
    h.read.mockResolvedValueOnce(settings({ isEnable: true, captchaRuleCount: 2 }));
    const user = userEvent.setup();
    const { unmount } = renderModal(settings({ isEnable: true }));
    await user.click(screen.getByRole("button", { name: "Switch" }));

    expect(await screen.findByRole("heading", { name: "Disable reCAPTCHA v3?" })).toBeTruthy();
    expect(
      await screen.findByText(
        "2 APIs need a captcha. From the next call, their apps must send a token for the reCAPTCHA v2 or hCaptcha configuration.",
      ),
    ).toBeTruthy();
    unmount();

    h.read.mockResolvedValueOnce(settings({ captchaRuleCount: 0 }));
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Switch" }));
    expect(await screen.findByText("No API needs a captcha at the moment.")).toBeTruthy();
  });

  it("a failed read shows 'Try again', which reads again", async () => {
    h.read
      .mockRejectedValueOnce(new Error("down"))
      .mockResolvedValueOnce(settings({ captchaRuleCount: 0 }));
    const user = userEvent.setup();
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Switch" }));

    expect(
      await screen.findByText("The number of APIs that need a captcha couldn't be read."),
    ).toBeTruthy();
    expect(yes().disabled).toBe(true);
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("No API needs a captcha at the moment.")).toBeTruthy();
    expect(yes().disabled).toBe(false);
  });

  it("confirming saves the flipped switch with the values just read and no secret", async () => {
    h.read.mockResolvedValue(settings({ captchaKey: "fresh-site", threshold: 0.8 }));
    const user = userEvent.setup();
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Switch" }));
    await waitFor(() => expect(yes().disabled).toBe(false));
    await user.click(yes());

    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({
        isEnable: true,
        captchaKey: "fresh-site",
        threshold: 0.8,
      }),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "reCAPTCHA v3 is on" });
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("a damaged row without a readable threshold is switched without sending one", async () => {
    h.read.mockResolvedValue(settings({ isEnable: true, captchaKey: null, threshold: null }));
    h.mutateAsync.mockResolvedValue(settings());
    const user = userEvent.setup();
    renderModal(settings({ isEnable: true }));
    await user.click(screen.getByRole("button", { name: "Switch" }));
    await waitFor(() => expect(yes().disabled).toBe(false));
    await user.click(yes());

    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({ isEnable: false, captchaKey: "" }),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "reCAPTCHA v3 is off" });
  });

  it("a refused switch-off keeps the dialog open and says why", async () => {
    h.read.mockResolvedValue(settings({ isEnable: true, captchaRuleCount: 3 }));
    h.mutateAsync.mockRejectedValue({
      errors: { code: "captcha_required_by_api_rules", count: "3" },
    });
    const user = userEvent.setup();
    renderModal(settings({ isEnable: true }));
    await user.click(screen.getByRole("button", { name: "Switch" }));
    await waitFor(() => expect(yes().disabled).toBe(false));
    await user.click(yes());

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors:
          "3 APIs need a captcha. Switch it off for them on the API Verification page, or enable a working reCAPTCHA v2 or hCaptcha configuration first.",
      }),
    );
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("any other failure shows the server's errors", async () => {
    h.read.mockResolvedValue(settings());
    h.mutateAsync.mockRejectedValue({ errors: { message: "boom" } });
    const user = userEvent.setup();
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Switch" }));
    await waitFor(() => expect(yes().disabled).toBe(false));
    await user.click(yes());

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { message: "boom" } }),
    );
  });
});
