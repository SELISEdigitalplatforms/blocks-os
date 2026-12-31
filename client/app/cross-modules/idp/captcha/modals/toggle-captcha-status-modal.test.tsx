import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("../hooks/use-captcha-config", () => ({
  useToggleCaptchaConfigStatus: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: (...a: unknown[]) => h.showErrorToast(...a),
  showSuccessToast: (...a: unknown[]) => h.showSuccessToast(...a),
}));

import { ToggleCaptchaStatusModal } from "./toggle-captcha-status-modal";
import type { ICaptchaConfig } from "../models/captcha";

const config = {
  id: "cfg-1",
  provider: "recaptcha",
  isEnable: true,
  captchaKey: "key",
  captchaGenerator: "EasyCaptchaGenerator",
  secretId: "sec-1",
} as unknown as ICaptchaConfig;

describe("ToggleCaptchaStatusModal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue({ ...config, isEnable: false });
  });

  it("shows a Disable trigger for an enabled config", () => {
    render(<ToggleCaptchaStatusModal configuration={config} />);
    expect(screen.getByRole("button", { name: /Disable/ })).toBeTruthy();
  });

  it("opens the confirmation and toggles the status on confirm, without sending a secret", async () => {
    render(<ToggleCaptchaStatusModal configuration={config} />);
    fireEvent.click(screen.getByRole("button", { name: /Disable/ }));
    expect(await screen.findByText("Disable CAPTCHA?")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith(
        expect.objectContaining({
          id: "cfg-1",
          isEnable: false,
          provider: "recaptcha",
          captchaKey: "key",
        }),
      ),
    );
    expect(h.mutateAsync.mock.calls[0][0]).not.toHaveProperty("captchaSecret");
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it("shows an Enable trigger for a disabled config", () => {
    render(<ToggleCaptchaStatusModal configuration={{ ...config, isEnable: false }} />);
    expect(screen.getByRole("button", { name: /Enable/ })).toBeTruthy();
  });

  it("shows an error toast when the toggle is rejected", async () => {
    h.mutateAsync.mockRejectedValueOnce({ errors: { general: "x" } });
    render(<ToggleCaptchaStatusModal configuration={config} />);
    fireEvent.click(screen.getByRole("button", { name: /Disable/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { general: "x" } }),
    );
  });

  it("says how many APIs need captcha when the server keeps the configuration for them (H11)", async () => {
    h.mutateAsync.mockRejectedValueOnce({
      status: 409,
      errors: { code: "captcha_required_by_api_rules", count: "3" },
    });
    render(<ToggleCaptchaStatusModal configuration={config} />);
    fireEvent.click(screen.getByRole("button", { name: /Disable/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Yes" }));
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: "3 APIs need a captcha. Switch it off for them on the API Verification page first.",
      }),
    );
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });
});
