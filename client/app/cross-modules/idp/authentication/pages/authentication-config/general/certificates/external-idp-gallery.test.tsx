import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import React from "react";
import { describe, expect, it, vi } from "vitest";
import {
  JwtSigningAlgorithm,
  type ThirdPartyJwtProvider,
} from "@/cross-modules/identifier/models/third-party-jwt-provider.model";

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  // The ui-kit tooltip re-exports these, so the mock has to carry them or every row action
  // renders as undefined.
  TooltipProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  Tooltip: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipTrigger: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipContent: () => null,
}));

import { ExternalIdpGallery, ExternalIdpGallerySkeleton } from "./external-idp-gallery";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const LABELS = ["Keycloak", "Okta", "Auth0", "Microsoft Entra ID (Azure AD)", "Others"];

const entry = (key: string, providerName: string, isActive = true): ThirdPartyJwtProvider => ({
  itemId: `id-${key}`,
  key,
  providerName,
  isActive,
  issuer: `https://${key}.example.com/`,
  audiences: [],
  algorithms: [JwtSigningAlgorithm.RS256],
  jwksUrl: `https://${key}.example.com/jwks`,
  publicCertificatePath: "",
  certificateSubject: "",
  certificateThumbprint: "",
  certificateNotAfter: null,
  hasSigningSecret: false,
  hasCertificatePassword: false,
  cookieKey: "",
  claimsMapping: { userId: "sub", email: "email", userName: "email", name: "name", roles: "" },
});

/** The spec's mixed list (Example 1). */
const MIXED = [
  entry("kc-main", "Keycloak"),
  entry("okta-a", "okta"),
  entry("entra-1", "Azure"),
  entry("legacy", "Ping"),
  entry("misc", "Others"),
];

const renderGallery = (providers: ThirdPartyJwtProvider[] = []) => {
  const actions = {
    onAdd: vi.fn(),
    onToggleActive: vi.fn(),
    onOpen: vi.fn(),
    onEdit: vi.fn(),
    onMapClaims: vi.fn(),
    onDelete: vi.fn(),
  };
  const view = render(
    <ExternalIdpGallery providers={providers} isTogglingActive={false} {...actions} />,
  );
  return { ...view, actions };
};

/** The card whose heading is `label`. */
const card = (label: string) => {
  const heading = screen.getByRole("heading", { level: 3, name: label });
  return heading.closest(".flex-col") as HTMLElement;
};

/** The 40 px logo tile of a card: the first child of its header row. */
const tileOf = (label: string) =>
  screen.getByRole("heading", { level: 3, name: label }).parentElement!
    .previousElementSibling as HTMLElement;

describe("ExternalIdpGallery", () => {
  it("renders one section with exactly the five types, in catalogue order (H1)", () => {
    renderGallery(MIXED);

    const section = screen.getByRole("heading", { level: 2, name: "Supported providers" });
    expect(section.closest("section")).toBeTruthy();
    expect(
      screen.getByText("Add a provider to accept the JWTs it issues on your APIs."),
    ).toBeTruthy();
    expect(screen.getAllByRole("heading", { level: 3 }).map((h) => h.textContent)).toEqual(LABELS);
  });

  it("gives each card a bordered logo tile, its description and an outline add button (H2)", () => {
    renderGallery();

    for (const label of LABELS.slice(0, 4)) {
      const tile = tileOf(label);
      expect(tile.className).toContain("h-10 w-10");
      expect(tile.className).toContain("border");
      expect(tile.querySelector("img")?.className).toContain("h-5 w-5");
    }
    // Others has no brand logo, so its tile is the fallback rather than an image.
    expect(tileOf("Others").querySelector("img")).toBeNull();

    expect(screen.getByText("Trust access tokens issued by a Keycloak realm.")).toBeTruthy();
    expect(screen.getByText("Trust access tokens from any other OIDC or JWT issuer.")).toBeTruthy();
    for (const label of LABELS) {
      const add = screen.getByRole("button", { name: `Add ${label}` });
      expect(add.getAttribute("title")).toBe(`Add ${label}`);
      expect(add.className).toContain("h-7 w-7");
    }
  });

  it("lays the cards out in one column, and two from 1024 px (H3)", () => {
    renderGallery();

    const grid = card("Keycloak").closest(".grid") as HTMLElement;
    expect(grid.className).toContain("grid-cols-1");
    expect(grid.className).toContain("lg:grid-cols-2");
    expect(grid.className).not.toMatch(/(^|\s)(sm|md):grid-cols-2/);
  });

  it("lists each provider under the type its name matches, ignoring case, in API order (H4, Example 1)", () => {
    renderGallery([...MIXED, entry("kc-second", "keycloak")]);

    const keycloak = within(card("Keycloak")).getByRole("list", {
      name: "Configured Keycloak providers",
    });
    expect(
      within(keycloak)
        .getAllByRole("listitem")
        .map((li) => li.querySelector("code")?.textContent),
    ).toEqual(["kc-main", "kc-second"]);

    const okta = within(card("Okta")).getByRole("listitem");
    expect(within(okta).getByText("okta-a")).toBeTruthy();
    expect(within(okta).getByText("Okta")).toBeTruthy();
    const oktaLogo = okta.querySelector("img") as HTMLImageElement;
    expect(oktaLogo.getAttribute("src")).toBe("/assets/images/okta_symbol.png");
    expect(oktaLogo.parentElement?.className).toContain("bg-white");

    expect(within(card("Auth0")).getByText("Not configured")).toBeTruthy();
    expect(within(card("Auth0")).queryByRole("list")).toBeNull();

    const azure = within(card("Microsoft Entra ID (Azure AD)")).getByRole("listitem");
    expect(within(azure).getByText("Microsoft Entra ID (Azure AD)")).toBeTruthy();
    expect(azure.querySelector("img")?.getAttribute("src")).toBe("/assets/images/azure.png");

    expect(within(card("Others")).getByRole("button", { name: "2 configured" })).toBeTruthy();
    expect(within(card("Keycloak")).getByRole("button", { name: "2 configured" })).toBeTruthy();
    expect(within(card("Okta")).getByRole("button", { name: "1 configured" })).toBeTruthy();
  });

  it("shows a name outside the catalogue under Others, as stored, with the fallback icon (C1)", () => {
    renderGallery([...MIXED, entry("blank", "  ")]);

    const items = within(card("Others")).getAllByRole("listitem");
    expect(items.map((li) => li.querySelector("span.font-semibold")?.textContent)).toEqual([
      "Ping",
      "Others",
      "Others",
    ]);
    for (const li of items) {
      expect(li.querySelector("img")).toBeNull();
      expect(li.querySelector('[aria-hidden="true"].bg-muted svg')).toBeTruthy();
    }
  });

  it("folds and unfolds a card's list from its count pill (H5)", async () => {
    renderGallery(MIXED);

    const pill = within(card("Keycloak")).getByRole("button", { name: "1 configured" });
    const list = within(card("Keycloak")).getByRole("list");
    expect(pill.getAttribute("aria-expanded")).toBe("true");
    expect(pill.getAttribute("aria-controls")).toBe(list.id);

    await userEvent.click(pill);
    expect(pill.getAttribute("aria-expanded")).toBe("false");
    expect(within(card("Keycloak")).queryByText("kc-main")).toBeNull();

    await userEvent.click(pill);
    expect(pill.getAttribute("aria-expanded")).toBe("true");
    expect(within(card("Keycloak")).getByText("kc-main")).toBeTruthy();
  });

  it("puts the Okta and Auth0 tiles on white and the others on the theme background (H11)", () => {
    renderGallery();

    for (const label of ["Okta", "Auth0"]) {
      expect(tileOf(label).className).toContain("bg-white");
      expect(tileOf(label).className).not.toContain("bg-background");
    }
    for (const label of ["Keycloak", "Microsoft Entra ID (Azure AD)"]) {
      expect(tileOf(label).className).toContain("bg-background");
      expect(tileOf(label).className).not.toContain("bg-white");
    }
  });

  it("shows every card as not configured when nothing is (H12)", () => {
    renderGallery([]);

    expect(screen.getAllByText("Not configured")).toHaveLength(5);
    expect(screen.queryByRole("list")).toBeNull();
    expect(screen.queryByText("No external IdP yet")).toBeNull();
  });

  it("keeps the empty pill out of the tab order and the add and count buttons in it (C13)", async () => {
    renderGallery([entry("kc-main", "Keycloak")]);

    const empty = within(card("Okta")).getByText("Not configured");
    expect(empty.tagName).toBe("SPAN");
    expect(empty.closest("button")).toBeNull();
    expect(empty.hasAttribute("tabindex")).toBe(false);

    const pill = within(card("Keycloak")).getByRole("button", { name: "1 configured" });
    expect(pill.className).toContain("focus-visible:ring-2");
    pill.focus();
    await userEvent.keyboard("{Enter}");
    expect(pill.getAttribute("aria-expanded")).toBe("false");
    await userEvent.keyboard(" ");
    expect(pill.getAttribute("aria-expanded")).toBe("true");

    await userEvent.tab();
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Add Okta" }));
  });

  it("asks to add the card's own type from its add button", async () => {
    const { actions } = renderGallery();

    await userEvent.click(
      screen.getByRole("button", { name: "Add Microsoft Entra ID (Azure AD)" }),
    );
    await userEvent.click(screen.getByRole("button", { name: "Add Others" }));

    expect(actions.onAdd.mock.calls).toEqual([["Azure"], ["Others"]]);
  });

  it("keeps every row action, named by key, and the details grid (H9)", async () => {
    const inactive = { ...entry("okta-a", "Okta", false), audiences: [] };
    const { actions } = renderGallery([inactive]);
    const row = within(card("Okta")).getByRole("listitem");

    expect(within(row).getByText("Inactive")).toBeTruthy();
    expect(within(row).getByText("Any (validation off)")).toBeTruthy();
    expect(within(row).getByText("https://okta-a.example.com/")).toBeTruthy();
    expect(within(row).getByText("RS256")).toBeTruthy();
    expect(within(row).getByText("sub")).toBeTruthy();

    await userEvent.click(within(row).getByRole("button", { name: "Map JWT claim for okta-a" }));
    await userEvent.click(within(row).getByRole("button", { name: "View details for okta-a" }));
    await userEvent.click(within(row).getByRole("button", { name: "Enable okta-a" }));
    await userEvent.click(within(row).getByRole("button", { name: "Edit okta-a" }));
    await userEvent.click(within(row).getByRole("button", { name: "Delete okta-a" }));

    expect(actions.onMapClaims).toHaveBeenCalledWith(inactive);
    expect(actions.onOpen).toHaveBeenCalledWith(inactive);
    expect(actions.onToggleActive).toHaveBeenCalledWith(inactive);
    expect(actions.onEdit).toHaveBeenCalledWith(inactive);
    expect(actions.onDelete).toHaveBeenCalledWith(inactive);
    // The action group wraps inside a half-width card instead of overflowing it.
    expect(
      within(row).getByRole("button", { name: "Delete okta-a" }).parentElement?.className,
    ).toContain("flex-wrap");
  });
});

describe("ExternalIdpGallerySkeleton", () => {
  it("is shaped like the gallery: a heading bar and five card skeletons in the same grid (H13)", () => {
    const { container } = render(<ExternalIdpGallerySkeleton />);

    const grid = container.querySelector(".grid") as HTMLElement;
    expect(grid.className).toContain("lg:grid-cols-2");
    expect(grid.children).toHaveLength(5);
    expect(container.querySelector(".h-4.w-40")).toBeTruthy();
    for (const skeletonCard of Array.from(grid.children)) {
      expect(skeletonCard.querySelector(".h-10.w-10")).toBeTruthy();
    }
  });
});

describe("ExternalIdpGallery access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <ExternalIdpGallery
          providers={[entry("kc-main", "Keycloak")]}
          isTogglingActive={false}
          onAdd={vi.fn()}
          onToggleActive={vi.fn()}
          onOpen={vi.fn()}
          onEdit={vi.fn()}
          onMapClaims={vi.fn()}
          onDelete={vi.fn()}
        />
      </WithGrants>,
    );

  it("view only: Details stays; no add, map, status, edit or delete control", () => {
    renderAs(["external-idp::view"]);
    expect(screen.getByRole("button", { name: /kc-main/ })).toBeTruthy();
    expect(
      screen
        .getAllByRole("button")
        .filter((b) => /Add|Edit|Delete|Map/.test(b.getAttribute("aria-label") ?? "")),
    ).toHaveLength(0);
  });

  it("manage brings the controls", () => {
    renderAs(["external-idp::view", "external-idp::manage"]);
    const edits = screen
      .getAllByRole("button")
      .filter((b) => /Edit/.test(b.getAttribute("aria-label") ?? ""));
    expect(edits).toHaveLength(1);
  });
});
