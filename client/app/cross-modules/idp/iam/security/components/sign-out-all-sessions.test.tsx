import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  sessions: undefined as unknown[] | undefined,
  mutateAsync: vi.fn(),
  isPending: false,
  callerId: "admin-1" as string | undefined,
  showSuccess: vi.fn(),
  useUserSessions: vi.fn(),
  useRevokeUserSessions: vi.fn(),
}));

vi.mock("../hooks", () => ({
  useUserSessions: (userId?: string) => {
    h.useUserSessions(userId);
    return { data: h.sessions };
  },
  useRevokeUserSessions: (userId?: string) => {
    h.useRevokeUserSessions(userId);
    return { mutateAsync: h.mutateAsync, isPending: h.isPending };
  },
}));
vi.mock("@seliseblocks/genesis-os/store", () => ({
  useAuthStore: () => ({ user: h.callerId === undefined ? null : { sub: h.callerId } }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showSuccessToast: (a: unknown) => h.showSuccess(a),
  showErrorToast: vi.fn(),
}));

import { HttpError } from "@seliseblocks/genesis-os/lib";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { SignOutAllSessions } from "./sign-out-all-sessions";

const PERSON = { firstName: "Ada", lastName: "Lovelace", email: "ada@example.com" };
const BUTTON = "Sign out all sessions";
const CANNOT_MANAGE = "You can't manage this user.";
const OWN_ACCOUNT =
  'To sign yourself out, use "Sign out everywhere" on the Sessions tab of your profile.';
const TOO_SHORT = "Enter a reason of at least 3 characters.";
const TOO_LONG = "Keep the reason to 500 characters or fewer.";
const FORBIDDEN = "You don't have permission to sign out all sessions of this person.";
const GENERIC = "Something went wrong. Try again.";

type Props = Partial<Parameters<typeof SignOutAllSessions>[0]>;

const renderButton = (props: Props = {}, grants: string[] | null = null) => {
  const ui = <SignOutAllSessions userId="u1" user={PERSON} {...props} />;
  return render(grants === null ? ui : <WithGrants grants={grants}>{ui}</WithGrants>);
};

const trigger = () => screen.getByRole("button", { name: BUTTON });
const reasonField = () => screen.getByRole("textbox", { name: "Reason" }) as HTMLTextAreaElement;
const dialog = () => screen.getByRole("dialog");
const confirmButton = () =>
  screen.getAllByRole("button", { name: BUTTON }).find((b) => dialog().contains(b)) as HTMLElement;

const openDialog = async (props: Props = {}) => {
  const user = userEvent.setup();
  renderButton(props);
  await user.click(trigger());
  return user;
};

const confirmReason = async (reason: string, props: Props = {}) => {
  const user = await openDialog(props);
  if (reason) await user.type(reasonField(), reason);
  await user.click(confirmButton());
  return user;
};

const httpError = (status: number, errors: Record<string, string> = {}) =>
  new HttpError(status, { errors });

beforeEach(() => {
  vi.clearAllMocks();
  h.sessions = [{ sessionId: "s1" }];
  h.isPending = false;
  h.callerId = "admin-1";
});

describe("SignOutAllSessions button", () => {
  it("is enabled above the list for a member with users::status, a manageable person and sessions (H1)", () => {
    renderButton({}, ["users::status"]);
    expect((trigger() as HTMLButtonElement).disabled).toBe(false);
    expect(screen.queryByTestId("disabled-reason")).toBeNull();
  });

  it("is not shown without users::status (C1)", () => {
    renderButton({}, ["users::view", "users::reset"]);
    expect(screen.queryByRole("button", { name: BUTTON })).toBeNull();
  });

  it("is disabled with the pointer to Sign out everywhere on the admin's own page (C3)", () => {
    h.callerId = "u1";
    renderButton({}, ["users::status"]);
    expect((trigger() as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByTestId("disabled-reason").textContent).toContain(OWN_ACCOUNT);
  });

  it("puts the own-account reason before the cannot-manage reason (first match applies)", () => {
    h.callerId = "u1";
    renderButton({ readOnlyReason: CANNOT_MANAGE });
    expect(screen.getByTestId("disabled-reason").textContent).toContain(OWN_ACCOUNT);
    expect(screen.getByTestId("disabled-reason").textContent).not.toContain(CANNOT_MANAGE);
  });

  it("is disabled with the existing reason, also for screen readers, for a person the admin may not manage (C2)", () => {
    renderButton({ readOnlyReason: CANNOT_MANAGE });
    expect((trigger() as HTMLButtonElement).disabled).toBe(true);
    const sr = screen.getByText(CANNOT_MANAGE);
    expect(sr.className).toContain("sr-only");
  });

  it("is disabled while the person is not loaded", () => {
    renderButton({ user: undefined });
    expect((trigger() as HTMLButtonElement).disabled).toBe(true);
    expect(screen.queryByTestId("disabled-reason")).toBeNull();
  });

  it("is disabled while the sessions are not loaded", () => {
    h.sessions = undefined;
    renderButton();
    expect((trigger() as HTMLButtonElement).disabled).toBe(true);
  });

  it("is disabled for an empty session list (C4)", () => {
    h.sessions = [];
    renderButton();
    expect((trigger() as HTMLButtonElement).disabled).toBe(true);
  });

  it("is enabled when no signed-in user is known and nothing else blocks it", () => {
    h.callerId = undefined;
    renderButton();
    expect((trigger() as HTMLButtonElement).disabled).toBe(false);
  });

  it("reads the sessions and the mutation of this person", () => {
    renderButton();
    expect(h.useUserSessions).toHaveBeenCalledWith("u1");
    expect(h.useRevokeUserSessions).toHaveBeenCalledWith("u1");
  });
});

describe("SignOutAllSessions dialog", () => {
  it("names the person, states the hint and starts with an empty reason (H2, H3)", async () => {
    await openDialog();
    expect(screen.getByRole("dialog", { name: "Sign out all sessions?" })).toBeTruthy();
    expect(screen.getByText("This ends all sessions of Ada Lovelace.")).toBeTruthy();
    expect(
      screen.getByText(
        "Required. Saved in the audit record and sent to this person in a notification.",
      ),
    ).toBeTruthy();
    expect(reasonField().value).toBe("");
    expect(reasonField().maxLength).toBe(500);
    expect(reasonField().placeholder).toBe("Why are you signing this person out?");
    expect(reasonField().getAttribute("aria-describedby")).toContain("form-item-description");
  });

  it("falls back to the email's local part for a person without a name", async () => {
    await openDialog({ user: { email: "grace@example.com" } });
    expect(screen.getByText("This ends all sessions of grace.")).toBeTruthy();
  });

  describe("long names (os#640)", () => {
    const LONG_LAST_NAME = "Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";
    const LONG_LOCAL_PART = "e2e.long.address.for.dialog.fit.checks.on.phones.abcdef";

    const expectWrapsAnywhere = (element: HTMLElement) => {
      expect(element.className).toContain("wrap-anywhere");
      expect(element.className).not.toContain("break-words");
      expect(element.className).not.toContain("wrap-break-word");
    };

    it("lets a 61 letter last name wrap at any letter, in full", async () => {
      expect(LONG_LAST_NAME).toHaveLength(61);
      await openDialog({
        user: { firstName: "Ada", lastName: LONG_LAST_NAME, email: "ada@example.com" },
      });
      const description = screen.getByText(`This ends all sessions of Ada ${LONG_LAST_NAME}.`);
      expectWrapsAnywhere(description);
    });

    it("lets the 55 character email name of a person without a name wrap, in full", async () => {
      expect(LONG_LOCAL_PART).toHaveLength(55);
      await openDialog({ user: { email: `${LONG_LOCAL_PART}@example.com` } });
      const description = screen.getByText(`This ends all sessions of ${LONG_LOCAL_PART}.`);
      expectWrapsAnywhere(description);
    });
  });

  it("sends the trimmed reason, closes and shows the plural count on full success (H4, H5)", async () => {
    h.mutateAsync.mockResolvedValue({ revokedSessions: 2, failedSessions: 0 });
    await confirmReason("  Lost laptop  ");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(h.mutateAsync).toHaveBeenCalledTimes(1);
    expect(h.mutateAsync).toHaveBeenCalledWith("Lost laptop");
    expect(h.showSuccess).toHaveBeenCalledWith({ description: "2 sessions ended." });
  });

  it("uses the singular for one ended session (H5)", async () => {
    h.mutateAsync.mockResolvedValue({ revokedSessions: 1, failedSessions: 0 });
    await confirmReason("Lost laptop");
    await waitFor(() =>
      expect(h.showSuccess).toHaveBeenCalledWith({ description: "1 session ended." }),
    );
  });

  it("treats 0 and 0 as a success (H6)", async () => {
    h.mutateAsync.mockResolvedValue({ revokedSessions: 0, failedSessions: 0 });
    await confirmReason("Lost laptop");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(h.showSuccess).toHaveBeenCalledWith({ description: "0 sessions ended." });
  });

  it("stays open with both numbers and the reason when sessions failed, and lets the admin retry (C7)", async () => {
    h.mutateAsync.mockResolvedValueOnce({ revokedSessions: 2, failedSessions: 1 });
    const user = await confirmReason("Lost laptop");
    expect((await screen.findByRole("alert")).textContent).toBe(
      "2 ended, 1 could not be ended. Try again.",
    );
    expect(reasonField().value).toBe("Lost laptop");
    expect(h.showSuccess).not.toHaveBeenCalled();

    h.mutateAsync.mockResolvedValueOnce({ revokedSessions: 1, failedSessions: 0 });
    await user.click(confirmButton());
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(h.mutateAsync).toHaveBeenCalledTimes(2);
    expect(h.showSuccess).toHaveBeenCalledWith({ description: "1 session ended." });
  });

  it.each([
    ["a 403 with an empty body", httpError(403), FORBIDDEN],
    ["a 403 from the platform", httpError(403, { error: "Feature_Access_Denied" }), FORBIDDEN],
    [
      "a 400 for the admin's own sessions",
      httpError(400, { error: "cannot_revoke_own_sessions", hint: "POST /auth/logout-all" }),
      OWN_ACCOUNT,
    ],
    ["a 400 invalid_reason", httpError(400, { error: "invalid_reason" }), GENERIC],
    ["a 404 user_not_found", httpError(404, { error: "user_not_found" }), GENERIC],
    ["a 500 without a response", httpError(500, { general: "Network request failed" }), GENERIC],
    ["a non-HTTP error", new Error("boom"), GENERIC],
  ])("keeps the dialog and reason with an announced error for %s (C8)", async (_, error, text) => {
    h.mutateAsync.mockRejectedValue(error);
    await confirmReason("Lost laptop");
    expect((await screen.findByRole("alert")).textContent).toBe(text);
    expect(screen.getByRole("dialog")).toBeTruthy();
    expect(reasonField().value).toBe("Lost laptop");
    expect(h.showSuccess).not.toHaveBeenCalled();
    expect(screen.queryByText("Network request failed")).toBeNull();
  });

  it("clears the request error on the next confirmation", async () => {
    h.mutateAsync.mockRejectedValueOnce(httpError(403));
    const user = await confirmReason("Lost laptop");
    expect(await screen.findByRole("alert")).toBeTruthy();
    let release: (v: unknown) => void = () => undefined;
    h.mutateAsync.mockReturnValueOnce(new Promise((resolve) => (release = resolve)));
    await user.click(confirmButton());
    await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
    await act(async () => release({ revokedSessions: 1, failedSessions: 0 }));
  });

  it.each([
    ["2 characters", "ab", TOO_SHORT],
    ["2 characters after trimming", "  ab  ", TOO_SHORT],
    ["an empty reason", "", TOO_SHORT],
  ])("sends nothing and shows the limit for %s (C5)", async (_, reason, text) => {
    await confirmReason(reason);
    expect(await screen.findByText(text)).toBeTruthy();
    expect(reasonField().getAttribute("aria-invalid")).toBe("true");
    expect(h.mutateAsync).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("accepts 3 characters (C5)", async () => {
    h.mutateAsync.mockResolvedValue({ revokedSessions: 1, failedSessions: 0 });
    await confirmReason("abc");
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledWith("abc"));
  });

  it("accepts 500 characters (C5)", async () => {
    h.mutateAsync.mockResolvedValue({ revokedSessions: 1, failedSessions: 0 });
    await openDialog();
    fireEvent.change(reasonField(), { target: { value: "x".repeat(500) } });
    fireEvent.submit(reasonField().closest("form") as HTMLFormElement);
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledWith("x".repeat(500)));
  });

  it("rejects 501 characters that bypass the field limit (C5)", async () => {
    await openDialog();
    fireEvent.change(reasonField(), { target: { value: "y".repeat(501) } });
    fireEvent.submit(reasonField().closest("form") as HTMLFormElement);
    expect(await screen.findByText(TOO_LONG)).toBeTruthy();
    expect(h.mutateAsync).not.toHaveBeenCalled();
  });

  it("sends one request for a double click (C6)", async () => {
    h.mutateAsync.mockReturnValue(new Promise(() => undefined));
    await openDialog();
    fireEvent.change(reasonField(), { target: { value: "Lost laptop" } });
    const form = reasonField().closest("form") as HTMLFormElement;
    fireEvent.submit(form);
    fireEvent.submit(form);
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    await new Promise((r) => setTimeout(r, 20));
    expect(h.mutateAsync).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("does not close on Escape while a request is in flight (C6)", async () => {
    h.mutateAsync.mockReturnValue(new Promise(() => undefined));
    const user = await confirmReason("Lost laptop");
    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    await user.keyboard("{Escape}");
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("disables both buttons and shows the pending label while pending (C6)", async () => {
    const user = userEvent.setup();
    const view = renderButton();
    await user.click(trigger());
    h.isPending = true;
    view.rerender(<SignOutAllSessions userId="u1" user={PERSON} />);
    const pending = screen.getByRole("button", { name: "Signing out..." }) as HTMLButtonElement;
    expect(pending.disabled).toBe(true);
    expect(dialog().contains(pending)).toBe(true);
    expect((screen.getByRole("button", { name: "Cancel" }) as HTMLButtonElement).disabled).toBe(
      true,
    );
    await user.keyboard("{Escape}");
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("sends nothing on cancel, returns focus to the button and starts empty next time (H8, H9)", async () => {
    const user = await openDialog();
    await user.type(reasonField(), "ab");
    await user.click(confirmButton());
    expect(await screen.findByText(TOO_SHORT)).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(document.activeElement).toBe(trigger()));
    expect(h.mutateAsync).not.toHaveBeenCalled();

    await user.click(trigger());
    expect(reasonField().value).toBe("");
    expect(screen.queryByText(TOO_SHORT)).toBeNull();
  });

  it("closes on Escape when nothing is pending and starts empty next time (H8)", async () => {
    const user = await openDialog();
    await user.type(reasonField(), "Lost laptop");
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await user.click(trigger());
    expect(reasonField().value).toBe("");
    expect(h.mutateAsync).not.toHaveBeenCalled();
  });

  it("drops a previous request error when reopened", async () => {
    h.mutateAsync.mockRejectedValue(httpError(403));
    const user = await confirmReason("Lost laptop");
    expect(await screen.findByRole("alert")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await user.click(trigger());
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("keeps keyboard focus inside the dialog (H9)", async () => {
    const user = await openDialog();
    expect(dialog().contains(document.activeElement)).toBe(true);
    for (let i = 0; i < 6; i += 1) {
      await user.tab();
      expect(dialog().contains(document.activeElement)).toBe(true);
    }
  });
});
