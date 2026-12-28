import { fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  cardProps: null as Record<string, unknown> | null,
  signOutAllProps: null as Record<string, unknown> | null,
  signOutAllMounts: 0,
  /** Render the real list and button (for the request count), not the stand-ins. */
  real: false,
  getSessions: vi.fn(),
  user: { itemId: "u1" } as Record<string, unknown>,
}));

vi.mock("@blocks-idp/iam/hooks/use-user", () => ({
  useGetUserById: () => ({ data: { data: h.user } }),
}));
vi.mock(
  "@blocks-idp/iam/hooks/use-user-manageability",
  () => import("@/test-utils/__mocks__/user-manageability.mock"),
);

vi.mock("@blocks-idp/iam/security/services/security.service", () => ({
  securityService: { getSessions: (uid?: string) => h.getSessions(uid) },
}));
vi.mock("@blocks-idp/iam/security/components/session-list-card", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@blocks-idp/iam/security/components/session-list-card")>();
  return {
    SessionListCard: (props: Parameters<typeof actual.SessionListCard>[0]) => {
      h.cardProps = props;
      if (h.real) return <actual.SessionListCard {...props} />;
      return <div data-testid="session-list-card" />;
    },
  };
});

vi.mock("@blocks-idp/iam/security/components/sign-out-all-sessions", async (importOriginal) => {
  const { useEffect, useState } = await import("react");
  const actual =
    await importOriginal<
      typeof import("@blocks-idp/iam/security/components/sign-out-all-sessions")
    >();
  const Stand = () => {
    // Stands in for the typed reason: state that must not carry over to another person.
    const [typed, setTyped] = useState("");
    useEffect(() => {
      h.signOutAllMounts += 1;
    }, []);
    return (
      <input
        data-testid="sign-out-all"
        value={typed}
        onChange={(event) => setTyped(event.target.value)}
      />
    );
  };
  return {
    SignOutAllSessions: (props: Parameters<typeof actual.SignOutAllSessions>[0]) => {
      h.signOutAllProps = props;
      return h.real ? <actual.SignOutAllSessions {...props} /> : <Stand />;
    },
  };
});

import { UserDevices } from "./user-devices";
import { manageability, resetManageability } from "@/test-utils/__mocks__/user-manageability.mock";

beforeEach(() => {
  vi.clearAllMocks();
  h.cardProps = null;
  h.signOutAllProps = null;
  h.signOutAllMounts = 0;
  h.real = false;
  resetManageability();
});

describe("UserDevices", () => {
  it("renders the session list for the given user", () => {
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    expect(screen.getByTestId("session-list-card")).toBeTruthy();
    expect(h.cardProps?.userId).toBe("u1");
  });

  it("enables the sign-out action", () => {
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    expect(h.cardProps?.showSignOut).toBe(true);
  });

  it("passes no reason for a user the caller can manage", () => {
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    expect(h.cardProps?.readOnlyReason).toBeUndefined();
  });

  it("passes the reason for a user the caller cannot manage", () => {
    manageability.blockedIds.add("u1");
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    expect(h.cardProps?.readOnlyReason).toBe("You can't manage this user.");
  });

  it("renders Sign out all sessions above the list with the person and the same reason", () => {
    manageability.blockedIds.add("u1");
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    const button = screen.getByTestId("sign-out-all");
    const list = screen.getByTestId("session-list-card");
    expect(button.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(h.signOutAllProps).toEqual({
      userId: "u1",
      user: h.user,
      readOnlyReason: "You can't manage this user.",
    });
  });

  it("passes no reason to Sign out all sessions for a manageable person", () => {
    render(<UserDevices id="u1" projectKey="tenant-1" />);
    expect(h.signOutAllProps?.readOnlyReason).toBeUndefined();
  });

  it("starts Sign out all sessions afresh for another person, so a typed reason is gone", () => {
    const view = render(<UserDevices id="u1" projectKey="tenant-1" />);
    fireEvent.change(screen.getByTestId("sign-out-all"), { target: { value: "Lost laptop" } });
    expect((screen.getByTestId("sign-out-all") as HTMLInputElement).value).toBe("Lost laptop");
    view.rerender(<UserDevices id="u2" projectKey="tenant-1" />);
    expect((screen.getByTestId("sign-out-all") as HTMLInputElement).value).toBe("");
    expect(h.signOutAllMounts).toBe(2);
    expect(h.signOutAllProps?.userId).toBe("u2");
  });

  it("sends one sessions request for the list and the button together (P1)", async () => {
    h.real = true;
    h.getSessions.mockResolvedValue([]);
    render(
      <QueryClientProvider client={new QueryClient()}>
        <UserDevices id="u1" projectKey="tenant-1" />
      </QueryClientProvider>,
    );
    const button = await screen.findByRole("button", { name: "Sign out all sessions" });
    await screen.findByText("No sessions");
    expect((button as HTMLButtonElement).disabled).toBe(true);
    expect(h.getSessions).toHaveBeenCalledTimes(1);
    expect(h.getSessions).toHaveBeenCalledWith("u1");
  });
});
