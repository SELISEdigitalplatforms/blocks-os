import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { MemoryRouter } from "react-router";

vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (path: string) => `/app/${path}`,
  useTheme: () => ({ theme: "light" }),
}));
vi.mock("../sso-provider-status-toggle", () => ({ SSoProviderStatusToggle: () => null }));

import { SSOProviderCard } from "./sso-provider-card";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import type { ISsoProviderConfigurationWithMeta } from "@blocks-idp/authentication/models/sso.model";

const configuration = {
  provider: "google",
  label: "Google",
  itemId: "sso-1",
  isAvailable: true,
  isDisabled: false,
  imageSrc: "/google.svg",
  description: "Sign in with Google",
} as unknown as ISsoProviderConfigurationWithMeta;

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <MemoryRouter>
        <SSOProviderCard configuration={configuration} />
      </MemoryRouter>
    </WithGrants>,
  );

describe("SSOProviderCard access (SPEC37 H13)", () => {
  it("view only: the card shows without its menu", () => {
    renderAs(["identity-providers::view"]);
    expect(screen.getByText("Google")).toBeTruthy();
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("manage brings the menu", () => {
    renderAs(["identity-providers::view", "identity-providers::manage"]);
    expect(screen.getByRole("button")).toBeTruthy();
  });
});
