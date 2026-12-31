import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { http } from "@/lib/http/http-client";
import { API_VERIFICATION_ENDPOINTS } from "../../constants/api-verification.constant";
import type {
  IApiVerificationItem,
  IApiVerificationList,
} from "../../models/api-verification.model";

const toasts = vi.hoisted(() => ({
  toast: vi.fn(),
  showSuccessToast: vi.fn(),
  showErrorToast: vi.fn(),
  showInfoToast: vi.fn(),
}));

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());
vi.mock("@/hooks/use-toast", () => toasts);

import { ApiVerificationPage } from "./api-verification-page";

const ARIA_CHECKED = "aria-checked";
const SEARCH = "Search APIs";
const SECRET = "os.secret.get-value";
const MAIL = "os.mail.send";
const IAM = "iam.user.deactivate";

const item = (over: Partial<IApiVerificationItem>): IApiVerificationItem => ({
  apiName: SECRET,
  service: "blocks-os-net-react",
  supportsCaptcha: true,
  supportsMfa: true,
  isPublic: false,
  inCatalog: true,
  requireCaptcha: false,
  requireMfa: false,
  allowUserless: false,
  allowBackground: false,
  ...over,
});

const list = (over: Partial<IApiVerificationList> = {}): IApiVerificationList => ({
  captchaAvailable: true,
  mfaAvailable: true,
  apis: [
    item({ apiName: SECRET }),
    item({ apiName: IAM, service: "blocks-iam" }),
    item({ apiName: MAIL, requireCaptcha: true }),
  ],
  ...over,
});

const renderPage = (grants: string[] = ["*"]) => {
  const Query = createWrapper();
  const Wrapper = ({ children }: { children: ReactNode }) => (
    <MemoryRouter initialEntries={["/app/p1/secret-management/api-verification"]}>
      <Query>
        <WithGrants grants={grants}>
          <Routes>
            <Route path="/app/:itemId/secret-management/api-verification" element={children} />
          </Routes>
        </WithGrants>
      </Query>
    </MemoryRouter>
  );
  return render(<ApiVerificationPage />, { wrapper: Wrapper });
};

const toggle = (api: string, column: string) =>
  screen.getByRole("switch", { name: `${api}: ${column}` });
const row = (api: string) => screen.getByText(api).closest("tr")!;

describe("ApiVerificationPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(http.get).mockResolvedValue(list());
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true });
  });

  it("shows one row per catalog API, sorted by service, with the service under the name and the current rule (H1, H2)", async () => {
    renderPage();

    await screen.findByText(SECRET);
    const rows = screen.getAllByRole("row").slice(1);
    expect(rows.map((r) => within(r).getAllByText(/\./)[0].textContent)).toEqual([
      IAM,
      MAIL,
      SECRET,
    ]);
    expect(within(row(SECRET)).getByText("blocks-os")).toBeTruthy();
    expect(within(row(IAM)).getByText("blocks-iam")).toBeTruthy();
    expect(toggle(SECRET, "Captcha").getAttribute(ARIA_CHECKED)).toBe("false");
    expect(toggle(MAIL, "Captcha").getAttribute(ARIA_CHECKED)).toBe("true");
    expect(http.get).toHaveBeenCalledTimes(1);
    expect(http.get).toHaveBeenCalledWith(API_VERIFICATION_ENDPOINTS.LIST);
  });

  it("shows option switches only while a check is on, and says Not available for the others (H17)", async () => {
    renderPage();

    await screen.findByText(SECRET);
    expect(screen.queryByRole("switch", { name: `${SECRET}: Calls without a user` })).toBeNull();
    expect(within(row(SECRET)).getAllByText("Not available")).toHaveLength(2);
    expect(toggle(MAIL, "Calls without a user").getAttribute(ARIA_CHECKED)).toBe("false");
    expect(toggle(MAIL, "Background work")).toBeTruthy();
  });

  it("hides a check the API does not support and shows the Public badge without options", async () => {
    vi.mocked(http.get).mockResolvedValue(
      list({
        apis: [
          item({
            apiName: "os.public.signup",
            supportsMfa: false,
            isPublic: true,
            requireCaptcha: true,
          }),
        ],
      }),
    );
    renderPage();

    await screen.findByText("os.public.signup");
    expect(screen.getByText("Public")).toBeTruthy();
    expect(screen.queryByRole("switch", { name: "os.public.signup: MFA" })).toBeNull();
    expect(screen.queryByRole("switch", { name: "os.public.signup: Background work" })).toBeNull();
  });

  it("saves a check at once with both options off, then shows the options (H3)", async () => {
    const user = userEvent.setup();
    vi.mocked(http.get)
      .mockResolvedValueOnce(list())
      .mockResolvedValue(list({ apis: [item({ apiName: SECRET, requireCaptcha: true })] }));
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${SECRET}: Captcha` }));

    expect(http.post).toHaveBeenCalledWith(API_VERIFICATION_ENDPOINTS.SAVE, {
      apiName: SECRET,
      requireCaptcha: true,
      requireMfa: false,
      allowUserless: false,
      allowBackground: false,
    });
    expect(await screen.findByRole("switch", { name: `${SECRET}: Background work` })).toBeTruthy();
    expect(toggle(SECRET, "Captcha").getAttribute(ARIA_CHECKED)).toBe("true");
    // One refresh after the save (P5).
    await waitFor(() => expect(http.get).toHaveBeenCalledTimes(2));
    expect(document.activeElement).toBe(toggle(SECRET, "Captcha"));
  });

  it("saves an option with the whole rule (H4)", async () => {
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${MAIL}: Background work` }));

    expect(http.post).toHaveBeenCalledWith(API_VERIFICATION_ENDPOINTS.SAVE, {
      apiName: MAIL,
      requireCaptcha: true,
      requireMfa: false,
      allowUserless: false,
      allowBackground: true,
    });
  });

  it("calls delete when the last check goes off (H5)", async () => {
    const user = userEvent.setup();
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${MAIL}: Captcha` }));

    expect(http.post).toHaveBeenCalledWith(API_VERIFICATION_ENDPOINTS.DELETE, { apiName: MAIL });
  });

  it("puts the switch back and says why when a save fails (H7)", async () => {
    const user = userEvent.setup();
    vi.mocked(http.post).mockRejectedValue({ status: 409, errors: { code: "mfa_not_enabled" } });
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${SECRET}: MFA` }));

    await waitFor(() =>
      expect(toasts.showErrorToast).toHaveBeenCalledWith({
        title: "The change could not be saved",
        errors: "Enable MFA first.",
      }),
    );
    await waitFor(() => expect(toggle(SECRET, "MFA").getAttribute(ARIA_CHECKED)).toBe("false"));
  });

  it("names an unexpected failure with a general message", async () => {
    const user = userEvent.setup();
    vi.mocked(http.post).mockRejectedValue(new Error("network"));
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${SECRET}: Captcha` }));

    await waitFor(() =>
      expect(toasts.showErrorToast).toHaveBeenCalledWith(
        expect.objectContaining({ errors: "Something went wrong. Try again." }),
      ),
    );
  });

  it("keeps the row's controls waiting until the answer arrives", async () => {
    const user = userEvent.setup();
    let answer: (value: unknown) => void = () => undefined;
    vi.mocked(http.post).mockReturnValue(new Promise((resolve) => (answer = resolve)));
    renderPage();

    await user.click(await screen.findByRole("switch", { name: `${MAIL}: Background work` }));
    expect(toggle(MAIL, "Calls without a user").getAttribute("aria-disabled")).toBe("true");
    await user.click(toggle(MAIL, "Calls without a user"));
    expect(http.post).toHaveBeenCalledTimes(1);

    await act(async () => answer({}));
    await waitFor(() =>
      expect(toggle(MAIL, "Calls without a user").getAttribute("aria-disabled")).toBeNull(),
    );
  });

  it("searches by name and filters by service together, and clears both (H9, H16)", async () => {
    const user = userEvent.setup();
    renderPage();

    await user.type(await screen.findByPlaceholderText(SEARCH), "nothing-like-this");
    expect(await screen.findByText("No results")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Clear filters" }));
    expect(await screen.findByText(IAM)).toBeTruthy();

    await user.click(screen.getByRole("combobox", { name: "Service" }));
    await user.click(screen.getByRole("option", { name: "blocks-os" }));
    await waitFor(() => expect(screen.queryByText(IAM)).toBeNull());
    expect(screen.getByText(SECRET)).toBeTruthy();
    expect(screen.getByText(MAIL)).toBeTruthy();
    expect(http.get).toHaveBeenCalledTimes(1);
  });

  it("disables everything for a viewer with one line saying so (H8)", async () => {
    renderPage(["api-verification::view"]);

    await screen.findByText(SECRET);
    expect(screen.getByText("You can view these settings but not change them.")).toBeTruthy();
    for (const control of screen.getAllByRole("switch")) {
      expect((control as HTMLButtonElement).disabled).toBe(true);
    }
  });

  it("with save only disables just switching off the last check, with the reason (H8)", async () => {
    renderPage(["api-verification::view", "api-verification::save"]);

    await screen.findByText(SECRET);
    expect(screen.getByText("You need delete access to switch off the last check.")).toBeTruthy();
    const last = toggle(MAIL, "Captcha") as HTMLButtonElement;
    expect(last.disabled).toBe(true);
    expect(last.getAttribute("aria-describedby")).toContain("api-verification-reason-needs-delete");
    expect((toggle(SECRET, "Captcha") as HTMLButtonElement).disabled).toBe(false);
    expect((toggle(MAIL, "Background work") as HTMLButtonElement).disabled).toBe(false);
  });

  it("with delete only allows only switching off the last check (H8)", async () => {
    renderPage(["api-verification::view", "api-verification::delete"]);

    await screen.findByText(SECRET);
    expect(screen.getByText("You can only switch off the last check of an API.")).toBeTruthy();
    expect((toggle(MAIL, "Captcha") as HTMLButtonElement).disabled).toBe(false);
    expect((toggle(SECRET, "Captcha") as HTMLButtonElement).disabled).toBe(true);
    expect((toggle(MAIL, "Calls without a user") as HTMLButtonElement).disabled).toBe(true);
  });

  it("gives the reason and the settings links when captcha and MFA are not set up, and still allows switching off (H6)", async () => {
    vi.mocked(http.get).mockResolvedValue(list({ captchaAvailable: false, mfaAvailable: false }));
    renderPage();

    await screen.findByText(SECRET);
    expect(screen.getByText(/Set up and enable a captcha first\./)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Captcha settings" }).getAttribute("href")).toBe(
      "/app/p1/secret-management/captcha",
    );
    expect(screen.getByRole("link", { name: "MFA settings" }).getAttribute("href")).toBe(
      "/app/p1/secret-management/mfa",
    );
    expect((toggle(SECRET, "Captcha") as HTMLButtonElement).disabled).toBe(true);
    expect((toggle(SECRET, "MFA") as HTMLButtonElement).disabled).toBe(true);
    expect(toggle(SECRET, "Captcha").getAttribute("aria-describedby")).toContain(
      "api-verification-reason-captcha",
    );
    expect((toggle(MAIL, "Captcha") as HTMLButtonElement).disabled).toBe(false);
  });

  it("shows the reason without a link to members who cannot open those pages (H6)", async () => {
    vi.mocked(http.get).mockResolvedValue(list({ captchaAvailable: false, mfaAvailable: false }));
    renderPage(["api-verification::view", "api-verification::save", "api-verification::delete"]);

    await screen.findByText(SECRET);
    expect(screen.getByText("Set up and enable a captcha first.")).toBeTruthy();
    expect(screen.getByText("Enable MFA first.")).toBeTruthy();
    expect(screen.queryByRole("link")).toBeNull();
  });

  it("keeps a rule whose API left the list, with a note, and allows only switching it off (H13)", async () => {
    vi.mocked(http.get).mockResolvedValue(
      list({
        apis: [
          item({
            apiName: MAIL,
            inCatalog: false,
            supportsCaptcha: false,
            supportsMfa: false,
            requireCaptcha: true,
          }),
          item({ apiName: SECRET, supportsCaptcha: false, requireCaptcha: true }),
        ],
      }),
    );
    renderPage();

    await screen.findByText(MAIL);
    expect(
      within(row(MAIL)).getByText(
        "This API is no longer in the list. You can only switch its checks off.",
      ),
    ).toBeTruthy();
    expect(within(row(SECRET)).getByText(/no longer offered for this API/)).toBeTruthy();
    expect((toggle(MAIL, "Captcha") as HTMLButtonElement).disabled).toBe(false);
    expect(screen.queryByRole("switch", { name: `${MAIL}: MFA` })).toBeNull();
    expect((toggle(MAIL, "Calls without a user") as HTMLButtonElement).disabled).toBe(true);
    expect(toggle(MAIL, "Captcha").getAttribute("aria-describedby")).toContain(
      `api-verification-note-${MAIL}`,
    );
  });

  it("shows the notice and the descriptions below the table, linked to the switches (H14, accessibility)", async () => {
    renderPage();

    await screen.findByText(SECRET);
    expect(
      screen.getByText(
        "Every call to a protected API needs a new check. A passed check is not remembered.",
      ),
    ).toBeTruthy();
    expect(screen.getByText("Every call must include a new captcha answer.")).toBeTruthy();
    expect(
      screen.getByText(
        "Every call must include a new code from the user's email or authenticator app.",
      ),
    ).toBeTruthy();
    expect(screen.getByText(/have no Blocks user cannot pass this check/)).toBeTruthy();
    expect(screen.getByText(/services that call the API with their own token/)).toBeTruthy();
    expect(screen.getByText(/workflows and other background jobs/)).toBeTruthy();
    const mfa = toggle(SECRET, "MFA").getAttribute("aria-describedby")!;
    expect(mfa).toContain("api-verification-description-mfa");
    expect(mfa).toContain("api-verification-mfa-note");
    expect(document.getElementById("api-verification-description-mfa")).toBeTruthy();
  });

  it("shows skeleton rows while loading", () => {
    vi.mocked(http.get).mockReturnValue(new Promise(() => undefined));
    renderPage();

    expect(screen.getByLabelText("Loading APIs").getAttribute("aria-busy")).toBe("true");
  });

  it("shows the empty state when no API can be protected yet (H9)", async () => {
    vi.mocked(http.get).mockResolvedValue(list({ apis: [] }));
    renderPage();

    expect(await screen.findByText("No APIs can be protected yet.")).toBeTruthy();
  });

  it("shows the load error and loads again with Try again (H9)", async () => {
    const user = userEvent.setup();
    vi.mocked(http.get).mockRejectedValueOnce(new Error("down")).mockResolvedValue(list());
    renderPage();

    await user.click(await screen.findByRole("button", { name: "Try again" }));

    expect(await screen.findByText(SECRET)).toBeTruthy();
    expect(http.get).toHaveBeenCalledTimes(2);
  });
});
