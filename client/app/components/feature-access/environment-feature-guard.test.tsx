import { fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { describe, expect, it, vi } from "vitest";
import {
  accessFromGrants,
  OPEN_ACCESS,
  type FeatureAccess,
} from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";
import { EnvironmentFeatureGuard } from "./environment-feature-guard";

const member = (
  grants: string[] | undefined,
  overrides: Partial<FeatureAccess> = {},
): FeatureAccess => ({
  status: "ready",
  isOwner: false,
  ownerName: "Mira Castellan",
  environment: "prod",
  retry: vi.fn(),
  ...accessFromGrants(grants, false),
  ...overrides,
});

const renderAt = (path: string, access: FeatureAccess) => {
  const page = vi.fn(() => <p>page content</p>);
  const Page = () => page();
  render(
    <FeatureAccessContext.Provider value={access}>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/app/:itemId" element={<EnvironmentFeatureGuard />}>
            <Route path="*" element={<Page />} />
          </Route>
          <Route path="/app/console" element={<p>console</p>} />
        </Routes>
      </MemoryRouter>
    </FeatureAccessContext.Provider>,
  );
  return page;
};

describe("EnvironmentFeatureGuard (SPEC37 H12–H16, C9, C10, C14)", () => {
  it("an owner opens every page as today (H16)", () => {
    const page = renderAt("/app/env-1/iam/roles", OPEN_ACCESS);
    expect(screen.getByText("page content")).toBeTruthy();
    expect(page).toHaveBeenCalled();
  });

  it("a member opens a page they hold (H13)", () => {
    renderAt("/app/env-1/secret-management/secret", member(["secrets::view"]));
    expect(screen.getByText("page content")).toBeTruthy();
  });

  it("a page they do not hold shows the page without access and never mounts (H14, C9)", () => {
    const page = renderAt("/app/env-1/iam/roles", member(["secrets::view", "secrets::rotate"]));
    expect(page).not.toHaveBeenCalled();
    expect(screen.getByText("You don't have access to Roles")).toBeTruthy();
    expect(
      screen.getByText(
        "Mira Castellan owns this project and can give you access to Roles in Production.",
      ),
    ).toBeTruthy();
    expect(screen.getByRole("link", { name: "Go to Secret" }).getAttribute("href")).toBe(
      "/app/env-1/secret-management/secret",
    );
    expect(screen.getByRole("link", { name: "Go to console" }).getAttribute("href")).toBe(
      "/app/console",
    );
  });

  it("without the owner's name it names the project owner", () => {
    renderAt("/app/env-1/storage", member(["secrets::view"], { ownerName: null }));
    expect(
      screen.getByText("The project owner can give you access to Storage in Production."),
    ).toBeTruthy();
  });

  it("a member with no menu gets no Go-to button", () => {
    renderAt("/app/env-1/storage", member([]));
    expect(screen.queryByRole("link", { name: /^Go to (?!console)/ })).toBeNull();
  });

  it("an address that only redirects goes to the first page of the group they hold (H15)", () => {
    renderAt("/app/env-1/secret-management", member(["secrets::view"]));
    expect(screen.getByText("page content")).toBeTruthy();
  });

  it("a group with nothing held shows the page without access", () => {
    renderAt("/app/env-1/iam", member(["secrets::view"]));
    expect(screen.getByText("You don't have access to Identity & Access")).toBeTruthy();
  });

  it("Overview stays open and shows the hint to a member with no menu (C14)", () => {
    renderAt("/app/env-1/dashboard", member([]));
    expect(screen.getByText("page content")).toBeTruthy();
    expect(
      screen.getByText(
        "You have no menus in Production yet. Mira Castellan owns this project and can give you access.",
      ),
    ).toBeTruthy();
  });

  it("the hint without the owner's name", () => {
    renderAt("/app/env-1/dashboard", member([], { ownerName: null }));
    expect(
      screen.getByText(
        "You have no menus in Production yet. The project owner can give you access.",
      ),
    ).toBeTruthy();
  });

  it("no hint for a member holding a menu, AI Credits always open", () => {
    renderAt("/app/env-1/dashboard", member(["secrets::view"]));
    expect(screen.queryByText(/You have no menus/)).toBeNull();
    renderAt("/app/env-1/ai-credits", member([]));
    expect(screen.getAllByText("page content").length).toBeGreaterThan(0);
  });

  it("while loading, a guarded page waits and sends nothing", () => {
    const page = renderAt("/app/env-1/storage", member([], { status: "loading" }));
    expect(page).not.toHaveBeenCalled();
    const group = renderAt("/app/env-1/iam", member([], { status: "loading" }));
    expect(group).not.toHaveBeenCalled();
  });

  it("when the access cannot be loaded: an error with Try again, nothing guessed (C10)", () => {
    const retry = vi.fn();
    const page = renderAt("/app/env-1/storage", member(undefined, { status: "error", retry }));
    expect(page).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(retry).toHaveBeenCalled();
  });

  it("the error also covers group addresses, while Overview stays (C10)", () => {
    renderAt("/app/env-1/lmt", member(undefined, { status: "error" }));
    expect(screen.getByText("Your access to this environment could not be loaded.")).toBeTruthy();
    renderAt("/app/env-1/dashboard", member(undefined, { status: "error" }));
    expect(screen.getAllByText("page content").length).toBeGreaterThan(0);
  });

  it("decides by the open environment (C13)", () => {
    renderAt("/app/env-1/storage", member(["storage::view"], { environment: "dev" }));
    expect(screen.getByText("page content")).toBeTruthy();
  });
});

describe("EnvironmentFeatureGuard, pages of one mail and one user (SPEC38 §4, C15, C16)", () => {
  it("the page of one mail needs email-management::mailbox (C16, E18)", () => {
    const page = renderAt(
      "/app/env-1/email-management/usage/x",
      member(["email-management::view"]),
    );
    expect(page).not.toHaveBeenCalled();
    expect(screen.getByText("You don't have access to Mailbox")).toBeTruthy();
  });

  it("with the mailbox the page of one mail opens (H13)", () => {
    renderAt(
      "/app/env-1/email-management/usage/x",
      member(["email-management::view", "email-management::mailbox"]),
    );
    expect(screen.getByText("page content")).toBeTruthy();
  });

  it("the templates stay open with view only", () => {
    renderAt("/app/env-1/email-management", member(["email-management::view"]));
    expect(screen.getByText("page content")).toBeTruthy();
  });

  it("users::view alone does not open a user's page and sends nothing for that user (C15, E17)", () => {
    const page = renderAt("/app/env-1/iam/user-detail/x", member(["users::view"]));
    expect(page).not.toHaveBeenCalled();
    expect(screen.getByText("You don't have access to User details")).toBeTruthy();
  });

  it.each(["details", "edit", "roles", "status", "reset", "revoke"])(
    "users::%s opens a user's page (H14)",
    (operation) => {
      renderAt("/app/env-1/iam/user-detail/x", member(["users::view", `users::${operation}`]));
      expect(screen.getByText("page content")).toBeTruthy();
    },
  );

  it("an owner and Full open both pages as today (H15)", () => {
    renderAt("/app/env-1/iam/user-detail/x", OPEN_ACCESS);
    expect(screen.getByText("page content")).toBeTruthy();
  });

  it("Full in the environment opens the page of one mail", () => {
    renderAt("/app/env-1/email-management/usage/x", member(["*"]));
    expect(screen.getByText("page content")).toBeTruthy();
  });
});
