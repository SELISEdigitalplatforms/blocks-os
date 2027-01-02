import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider, onlineManager } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ITenantLoginPolicy } from "@blocks-idp/authentication/models/login-policy.model";

const h = vi.hoisted(() => ({
  getTenantPolicy: vi.fn(),
  saveTenantPolicy: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  canManage: true,
  tenantId: "tenant-1",
}));

// The real query and save hooks run; only the IAM calls are made up (os#660 §6.3.5).
vi.mock("@blocks-idp/authentication/services/login-policy.service", () => ({
  loginPolicyService: {
    getTenantPolicy: h.getTenantPolicy,
    saveTenantPolicy: h.saveTenantPolicy,
  },
}));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: h.tenantId } }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("@/lib/feature-access/feature-access-context", () => ({
  useCan: () => (feature: string, operation: string) =>
    h.canManage || !(feature === "iam-settings" && operation === "manage"),
}));

import { SignInMethodsCard } from "./sign-in-methods-card";

const EMBEDDED = "Embedded login";
const OIDC = "OIDC login";
const PASSWORD = "Password";
const SOCIAL = "Social";
const EMAIL_CODE = "Email code";
const SERVER_ERRORS = { login_policy_locks_everyone: "Nobody could sign in." };
const LOCKED =
  "At least one place (Embedded or OIDC) and one method (Password or Social) must stay on.";
const EMAIL_CODE_HINT = "A code sent to the user's email. Works only in your app's own login form.";
const NEEDS_EMBEDDED = "Email code works only while Embedded login is on.";
const NOT_LOADED = "Nothing was saved, because the latest settings could not be loaded. Try again.";
const LOAD_ERROR =
  "Unable to load configuration. Check that the IAM API is reachable and you are signed in.";

type PolicyKey = keyof ITenantLoginPolicy;

const SWITCHES: Array<[PolicyKey, string]> = [
  ["allowEmbedded", EMBEDDED],
  ["allowOidc", OIDC],
  ["allowPassword", PASSWORD],
  ["allowSocial", SOCIAL],
  ["allowEmailOtp", EMAIL_CODE],
];

const POLICY: ITenantLoginPolicy = {
  allowEmbedded: true,
  allowOidc: true,
  allowPassword: true,
  allowSocial: true,
  allowEmailOtp: false,
};

const answer = (overrides: Partial<ITenantLoginPolicy> = {}) => ({
  isSuccess: true,
  loginPolicy: { ...POLICY, ...overrides },
});

/** A promise that the test settles later. */
const deferred = <T,>() => {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
};

/** The app's query rules that matter here: answers are fresh for 60 seconds. */
const makeClient = () =>
  new QueryClient({
    defaultOptions: {
      queries: { staleTime: 60_000, retry: false },
      mutations: { retry: false },
    },
  });

const renderCard = (client: QueryClient = makeClient()) => {
  const view = render(
    <QueryClientProvider client={client}>
      <SignInMethodsCard />
    </QueryClientProvider>,
  );
  return { client, ...view };
};

const toggle = (name: string) => screen.getByRole("switch", { name });
const isOn = (name: string) => toggle(name).getAttribute("aria-checked") === "true";
const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;
const shown = () => Object.fromEntries(SWITCHES.map(([key, name]) => [key, isOn(name)]));
const waitForCard = () => screen.findByRole("switch", { name: EMBEDDED });

/** New values come from IAM while the card is open (the next read after 60 seconds). */
const readAgain = async (client: QueryClient, next: ReturnType<typeof answer>) => {
  h.getTenantPolicy.mockResolvedValue(next);
  await act(() => client.invalidateQueries());
};

describe("SignInMethodsCard", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.canManage = true;
    h.tenantId = "tenant-1";
    h.getTenantPolicy.mockResolvedValue(answer());
    h.saveTenantPolicy.mockResolvedValue({ isSuccess: true });
  });

  afterEach(() => {
    vi.useRealTimers();
    onlineManager.setOnline(true);
  });

  it("loads the saved values into the switches", async () => {
    h.getTenantPolicy.mockResolvedValue(answer({ allowEmbedded: false, allowSocial: false }));
    renderCard();
    await waitForCard();
    expect(isOn(EMBEDDED)).toBe(false);
    expect(isOn(OIDC)).toBe(true);
    expect(isOn(PASSWORD)).toBe(true);
    expect(isOn(SOCIAL)).toBe(false);
    expect(screen.getByText("Choose how users of this project can sign in.")).toBeTruthy();
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
  });

  it("blocks Save and warns when no place is on", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMBEDDED));
    await user.click(toggle(OIDC));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    await user.click(saveButton());
    expect(h.saveTenantPolicy).not.toHaveBeenCalled();
  });

  it("blocks Save and warns when no method is on, and frees it again", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(PASSWORD));
    await user.click(toggle(SOCIAL));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    await user.click(toggle(SOCIAL));
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
  });

  it("saves the four values, with email code sign-in left off, and shows a success toast", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMBEDDED));
    await user.click(toggle(SOCIAL));
    await user.click(saveButton());
    await waitFor(() => expect(h.saveTenantPolicy).toHaveBeenCalledTimes(1));
    expect(h.saveTenantPolicy).toHaveBeenCalledWith({
      allowEmbedded: false,
      allowOidc: true,
      allowPassword: true,
      allowSocial: false,
      allowEmailOtp: false,
    });
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
  });

  // H2: the new row sits after Social, with its hint.
  it("shows Email code after Social, off by default", async () => {
    renderCard();
    await waitForCard();
    const names = screen.getAllByRole("switch").map((node) => node.getAttribute("aria-label"));
    expect(names).toEqual([EMBEDDED, OIDC, PASSWORD, SOCIAL, EMAIL_CODE]);
    expect(isOn(EMAIL_CODE)).toBe(false);
    expect(screen.getByText(EMAIL_CODE_HINT)).toBeTruthy();
    expect(screen.queryByText(NEEDS_EMBEDDED)).toBeNull();
  });

  // H3: the saved state shows.
  it("shows Email code on when it is saved on", async () => {
    h.getTenantPolicy.mockResolvedValue(answer({ allowEmailOtp: true }));
    renderCard();
    await waitForCard();
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // H5, C11: turning it on sends allowEmailOtp true and keeps the four other values.
  it("sends allowEmailOtp true with the other values unchanged", async () => {
    h.getTenantPolicy.mockResolvedValue(answer({ allowOidc: false }));
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMAIL_CODE));
    expect(isOn(EMAIL_CODE)).toBe(true);
    await user.click(saveButton());
    await waitFor(() => expect(h.saveTenantPolicy).toHaveBeenCalledTimes(1));
    expect(h.saveTenantPolicy).toHaveBeenCalledWith({
      allowEmbedded: true,
      allowOidc: false,
      allowPassword: true,
      allowSocial: true,
      allowEmailOtp: true,
    });
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
  });

  // H11: Space on the focused switch toggles it.
  it("toggles Email code with the keyboard", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    toggle(EMAIL_CODE).focus();
    await user.keyboard(" ");
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // C3: Email code does not count as a remaining method.
  it("keeps Save disabled and warns when Password and Social are off, even with Email code on", async () => {
    h.getTenantPolicy.mockResolvedValue(answer({ allowEmailOtp: true }));
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(PASSWORD));
    await user.click(toggle(SOCIAL));
    expect(screen.getByText(LOCKED)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
  });

  // C4: a warning only; Save stays enabled.
  it("warns when Email code is on and Embedded login is off, and still saves", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMAIL_CODE));
    expect(screen.queryByText(NEEDS_EMBEDDED)).toBeNull();
    await user.click(toggle(EMBEDDED));
    const warning = screen.getByText(NEEDS_EMBEDDED);
    expect(warning.getAttribute("role")).toBe("alert");
    expect(screen.queryByText(LOCKED)).toBeNull();
    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());
    await waitFor(() => expect(h.saveTenantPolicy).toHaveBeenCalledTimes(1));
    expect(h.saveTenantPolicy).toHaveBeenCalledWith(
      expect.objectContaining({ allowEmbedded: false, allowEmailOtp: true }),
    );
  });

  // C5, os#660 C12: the existing error toast, and the unsaved choice stays on screen.
  it("keeps the unsaved Email code choice when the save fails", async () => {
    const errors = { grant_not_allowed: "Not allowed." };
    h.saveTenantPolicy.mockResolvedValue({ isSuccess: false, errors });
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMAIL_CODE));
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors }));
    expect(h.showSuccessToast).not.toHaveBeenCalled();
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  // C6: without iam-settings manage access there is no Save.
  it("shows no Save without iam-settings manage access", async () => {
    h.canManage = false;
    renderCard();
    await waitForCard();
    expect(toggle(EMAIL_CODE)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull();
  });

  it("shows the server errors when the save is refused", async () => {
    h.saveTenantPolicy.mockResolvedValue({ isSuccess: false, errors: SERVER_ERRORS });
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: SERVER_ERRORS }));
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });

  it("shows the errors of a rejected request (HTTP 400)", async () => {
    h.saveTenantPolicy.mockRejectedValue({ errors: SERVER_ERRORS });
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(saveButton());
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: SERVER_ERRORS }));
  });

  it("shows a load error and no switches when the policy cannot be read", async () => {
    h.getTenantPolicy.mockRejectedValue(new Error("offline"));
    renderCard();
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(screen.queryByRole("switch")).toBeNull();
  });

  // ─── os#660 §6.3 (#650): the card shows what is saved and saves only what the admin changed ───

  describe("shows new values after 60 seconds (H8)", () => {
    it.each(
      SWITCHES.flatMap(([key, name]) =>
        [true, false].map((to) => [name, to ? "on" : "off", key, to] as const),
      ),
    )("%s turned %s by another admin", async (name, _state, key, to) => {
      vi.useFakeTimers({ toFake: ["Date"] });
      h.getTenantPolicy.mockResolvedValue(answer({ [key]: !to }));
      const { client, unmount } = renderCard();
      await waitForCard();
      expect(isOn(name)).toBe(!to);
      unmount();

      h.getTenantPolicy.mockResolvedValue(answer({ [key]: to }));
      vi.setSystemTime(Date.now() + 61_000);
      renderCard(client);
      await waitFor(() => expect(isOn(name)).toBe(to));
      expect(h.getTenantPolicy).toHaveBeenCalledTimes(2);
    });
  });

  it("returning within 60 seconds sends no read (C8)", async () => {
    const { client, unmount } = renderCard();
    await waitForCard();
    unmount();
    renderCard(client);
    await waitForCard();
    expect(h.getTenantPolicy).toHaveBeenCalledTimes(1);
  });

  describe("keeps an unsaved change when new values arrive (H9)", () => {
    it.each(SWITCHES)("%s", async (key, name) => {
      const user = userEvent.setup();
      const { client } = renderCard();
      await waitForCard();
      await user.click(toggle(name));

      // Every other switch changes on the server; the changed one is still the old value there.
      const next = Object.fromEntries(
        SWITCHES.map(([other]) => [other, other === key ? POLICY[other] : !POLICY[other]]),
      ) as Partial<ITenantLoginPolicy>;
      await readAgain(client, answer(next));

      await waitFor(() => expect(shown()).toEqual({ ...POLICY, ...next, [key]: !POLICY[key] }));
    });
  });

  it("a switch set back to the saved value follows later new values again (H12)", async () => {
    const user = userEvent.setup();
    const { client } = renderCard();
    await waitForCard();
    await user.click(toggle(SOCIAL));
    await user.click(toggle(SOCIAL));
    await readAgain(client, answer({ allowSocial: false }));
    await waitFor(() => expect(isOn(SOCIAL)).toBe(false));
  });

  it("sends both changes, after one read and before no other (H10, H13)", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(SOCIAL));
    // Another admin turned Email code on; this page has not read it yet.
    h.getTenantPolicy.mockClear();
    h.getTenantPolicy.mockResolvedValue(answer({ allowEmailOtp: true }));
    await user.click(saveButton());

    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    expect(h.getTenantPolicy).toHaveBeenCalledTimes(1);
    expect(h.saveTenantPolicy).toHaveBeenCalledTimes(1);
    expect(h.saveTenantPolicy).toHaveBeenCalledWith({
      ...POLICY,
      allowSocial: false,
      allowEmailOtp: true,
    });
    expect(h.getTenantPolicy.mock.invocationCallOrder[0]).toBeLessThan(
      h.saveTenantPolicy.mock.invocationCallOrder[0],
    );
    // No read after the save: the cache holds what was sent.
    expect(shown()).toEqual({ ...POLICY, allowSocial: false, allowEmailOtp: true });
    expect(h.getTenantPolicy).toHaveBeenCalledTimes(1);
  });

  it("same switch, same value: the save works and the value stays (H11)", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(EMAIL_CODE));
    h.getTenantPolicy.mockResolvedValue(answer({ allowEmailOtp: true }));
    await user.click(saveButton());
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    expect(h.saveTenantPolicy).toHaveBeenCalledWith({ ...POLICY, allowEmailOtp: true });
    expect(isOn(EMAIL_CODE)).toBe(true);
  });

  it("save without a change reads and sends the latest values", async () => {
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    h.getTenantPolicy.mockResolvedValue(answer({ allowOidc: false }));
    await user.click(saveButton());
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    expect(h.saveTenantPolicy).toHaveBeenCalledWith({ ...POLICY, allowOidc: false });
    expect(isOn(OIDC)).toBe(false);
  });

  describe("read fails on Save (C9)", () => {
    it.each([
      ["the read fails", () => h.getTenantPolicy.mockRejectedValue(new Error("Failed to fetch"))],
      ["the answer is refused", () => h.getTenantPolicy.mockResolvedValue({ isSuccess: false })],
      [
        "the answer has no values",
        () => h.getTenantPolicy.mockResolvedValue({ isSuccess: true, loginPolicy: null }),
      ],
    ])("%s: no save, the message, and the change stays", async (_label, failRead) => {
      const user = userEvent.setup();
      renderCard();
      await waitForCard();
      await user.click(toggle(SOCIAL));
      failRead();
      await user.click(saveButton());
      await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: NOT_LOADED }));
      expect(h.saveTenantPolicy).not.toHaveBeenCalled();
      expect(h.showSuccessToast).not.toHaveBeenCalled();
      expect(isOn(SOCIAL)).toBe(false);
      expect(saveButton().disabled).toBe(false);
    });

    it("offline: the save does not wait for the connection and shows the message", async () => {
      const user = userEvent.setup();
      renderCard();
      await waitForCard();
      await user.click(toggle(SOCIAL));
      onlineManager.setOnline(false);
      h.getTenantPolicy.mockRejectedValue(new TypeError("Failed to fetch"));
      await user.click(saveButton());
      await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: NOT_LOADED }));
      expect(h.saveTenantPolicy).not.toHaveBeenCalled();
      expect(isOn(SOCIAL)).toBe(false);
    });
  });

  it("a later read that fails keeps the card with its values and changes (C10)", async () => {
    const user = userEvent.setup();
    const { client } = renderCard();
    await waitForCard();
    await user.click(toggle(SOCIAL));
    h.getTenantPolicy.mockRejectedValue(new Error("Failed to fetch"));
    await act(() => client.invalidateQueries());
    await waitFor(() => expect(h.getTenantPolicy).toHaveBeenCalledTimes(2));
    expect(screen.queryByText(LOAD_ERROR)).toBeNull();
    expect(shown()).toEqual({ ...POLICY, allowSocial: false });
  });

  describe("lockout after the read (C11)", () => {
    it.each([
      [
        "Password and Social",
        { allowPassword: false },
        SOCIAL,
        { allowPassword: false, allowSocial: false },
      ],
      [
        "Embedded and OIDC login",
        { allowEmbedded: false },
        OIDC,
        { allowEmbedded: false, allowOidc: false },
      ],
    ] as const)("%s: the warning, and nothing is sent", async (_label, server, name, expected) => {
      const user = userEvent.setup();
      renderCard();
      await waitForCard();
      await user.click(toggle(name));
      h.getTenantPolicy.mockResolvedValue(answer(server));
      await user.click(saveButton());

      expect(await screen.findByText(LOCKED)).toBeTruthy();
      expect(h.saveTenantPolicy).not.toHaveBeenCalled();
      expect(h.showErrorToast).not.toHaveBeenCalled();
      expect(h.showSuccessToast).not.toHaveBeenCalled();
      expect(shown()).toEqual({ ...POLICY, ...expected });
      expect(saveButton().disabled).toBe(true);
    });
  });

  it("while a save runs, all five switches and Save are off (C13)", async () => {
    const read = deferred<ReturnType<typeof answer>>();
    const user = userEvent.setup();
    renderCard();
    await waitForCard();
    await user.click(toggle(SOCIAL));
    h.getTenantPolicy.mockReturnValue(read.promise);
    await user.click(saveButton());

    await waitFor(() => expect(saveButton().disabled).toBe(true));
    for (const [, name] of SWITCHES) expect(toggle(name)).toHaveProperty("disabled", true);

    await act(async () => read.resolve(answer()));
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    for (const [, name] of SWITCHES) expect(toggle(name)).toHaveProperty("disabled", false);
  });

  it("no switch jumps back, also when an older read ends late (H14, C14)", async () => {
    const user = userEvent.setup();
    const { client } = renderCard();
    await waitForCard();
    await user.click(toggle(SOCIAL));

    // An older read starts and is still running when Save is pressed.
    const older = deferred<ReturnType<typeof answer>>();
    h.getTenantPolicy.mockReturnValueOnce(older.promise);
    await act(async () => {
      void client.invalidateQueries();
    });
    await waitFor(() => expect(h.getTenantPolicy).toHaveBeenCalledTimes(2));

    // Record Social at every change of the page from now on, not only at the end.
    const seen: Array<string | null> = [toggle(SOCIAL).getAttribute("aria-checked")];
    const observer = new MutationObserver(() => {
      seen.push(
        screen.queryByRole("switch", { name: SOCIAL })?.getAttribute("aria-checked") ?? null,
      );
    });
    observer.observe(document.body, { attributes: true, childList: true, subtree: true });

    // The read on Save is slow too, so the page renders while the save runs.
    const latest = deferred<ReturnType<typeof answer>>();
    h.getTenantPolicy.mockReturnValue(latest.promise);
    await user.click(saveButton());
    await waitFor(() => expect(saveButton().disabled).toBe(true));
    await act(async () => latest.resolve(answer()));
    await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
    await waitFor(() => expect(saveButton().disabled).toBe(false));
    await act(async () => older.resolve(answer()));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    observer.disconnect();

    expect(h.saveTenantPolicy).toHaveBeenCalledWith({ ...POLICY, allowSocial: false });
    expect(seen.length).toBeGreaterThan(1);
    expect(seen.every((state) => state === "false")).toBe(true);
    expect(isOn(SOCIAL)).toBe(false);
  });

  it("keeps one form state per project", async () => {
    const user = userEvent.setup();
    const client = makeClient();
    const { rerender } = renderCard(client);
    await waitForCard();
    await user.click(toggle(SOCIAL));
    expect(isOn(SOCIAL)).toBe(false);

    h.tenantId = "tenant-2";
    rerender(
      <QueryClientProvider client={client}>
        <SignInMethodsCard />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(h.getTenantPolicy).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(isOn(SOCIAL)).toBe(true));
  });
});
