import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import type { ICaptchaV3Config } from "../../models/captcha-v3";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("../../hooks/use-captcha-v3", () => ({
  useDeleteCaptchaV3Config: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

import { DeleteRecaptchaV3Modal } from "./delete-recaptcha-v3-modal";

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

const renderModal = (current: ICaptchaV3Config) =>
  render(
    <DeleteRecaptchaV3Modal settings={current}>
      <DialogTrigger asChild>
        <button type="button">Remove</button>
      </DialogTrigger>
    </DeleteRecaptchaV3Modal>,
  );

const SWITCH_OFF =
  "2 APIs need a captcha. From the next call, their apps must send a token for the reCAPTCHA v2 or hCaptcha configuration.";

describe("DeleteRecaptchaV3Modal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue(undefined);
  });

  it("asks for confirmation and deletes", async () => {
    const user = userEvent.setup();
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Remove" }));

    expect(
      await screen.findByRole("heading", { name: "Delete reCAPTCHA v3 settings?" }),
    ).toBeTruthy();
    expect(screen.queryByText(SWITCH_OFF)).toBeNull();
    await user.click(screen.getByRole("button", { name: "Yes, delete" }));

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "reCAPTCHA v3 settings deleted",
    });
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("while v3 is on, it also shows the text of switching off", async () => {
    const user = userEvent.setup();
    renderModal(settings({ isEnable: true }));
    await user.click(screen.getByRole("button", { name: "Remove" }));

    expect(await screen.findByText(SWITCH_OFF)).toBeTruthy();
  });

  it("a refused delete keeps the dialog open and says why", async () => {
    h.mutateAsync.mockRejectedValue({
      errors: { code: "captcha_required_by_api_rules", count: "2" },
    });
    const user = userEvent.setup();
    renderModal(settings({ isEnable: true }));
    await user.click(screen.getByRole("button", { name: "Remove" }));
    await user.click(await screen.findByRole("button", { name: "Yes, delete" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors:
          "2 APIs need a captcha. Switch it off for them on the API Verification page, or enable a working reCAPTCHA v2 or hCaptcha configuration first.",
      }),
    );
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("any other failure shows the server's errors, and the button is disabled while deleting", async () => {
    h.mutateAsync.mockRejectedValue({ errors: { message: "boom" } });
    const user = userEvent.setup();
    const { unmount } = renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Remove" }));
    await user.click(await screen.findByRole("button", { name: "Yes, delete" }));
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { message: "boom" } }),
    );
    unmount();

    h.isPending = true;
    renderModal(settings());
    await user.click(screen.getByRole("button", { name: "Remove" }));
    expect(
      ((await screen.findByRole("button", { name: "Yes, delete" })) as HTMLButtonElement).disabled,
    ).toBe(true);
  });
});
