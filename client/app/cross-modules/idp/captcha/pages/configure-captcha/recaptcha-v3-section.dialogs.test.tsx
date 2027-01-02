import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import type { ICaptchaV3Config } from "../../models/captcha-v3";

// The real dialogs with the section's real icon buttons: each button must open its dialog
// (the buttons are the children of a DialogTrigger and a TooltipTrigger).
const settings: ICaptchaV3Config = {
  isEnable: false,
  captchaKey: "site-key-v3",
  threshold: 0.5,
  secretId: "sec-v3",
  secretStatus: "active",
  isUsable: true,
  captchaRuleCount: 3,
};

vi.mock("@/components/ui-kits/tooltip/tooltip", () => ({
  Tooltip: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipTrigger: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipContent: () => null,
}));
vi.mock("../../services/captcha-v3.service", () => ({
  captchaV3Service: {
    getCaptchaV3Config: () => Promise.resolve(settings),
    saveCaptchaV3Config: vi.fn(),
    deleteCaptchaV3Config: vi.fn(),
  },
}));

import { RecaptchaV3Section } from "./recaptcha-v3-section";

describe("RecaptchaV3Section with its dialogs", () => {
  beforeEach(() => vi.clearAllMocks());

  it.each([
    ["Edit reCAPTCHA v3", "Edit reCAPTCHA v3"],
    ["Enable reCAPTCHA v3", "Enable reCAPTCHA v3?"],
    ["Delete reCAPTCHA v3", "Delete reCAPTCHA v3 settings?"],
  ])("the button %j opens its dialog", async (button, heading) => {
    const user = userEvent.setup();
    render(<RecaptchaV3Section projectKey="tenant-1" />, { wrapper: createWrapper() });

    await user.click(await screen.findByRole("button", { name: button }));

    expect(await screen.findByRole("heading", { name: heading })).toBeTruthy();
  });

  it("the switch dialog shows the number of APIs read on opening", async () => {
    const user = userEvent.setup();
    render(<RecaptchaV3Section projectKey="tenant-1" />, { wrapper: createWrapper() });

    await user.click(await screen.findByRole("button", { name: "Enable reCAPTCHA v3" }));

    expect(await screen.findByText(/^3 APIs need a captcha\./)).toBeTruthy();
  });
});
