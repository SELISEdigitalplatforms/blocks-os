import fs from "fs";
import path from "path";
import { describe, expect, it } from "vitest";
import {
  externalIdpLabel,
  findExternalIdp,
  groupByCatalogue,
  providers,
} from "./authentication.constant";

describe("external IdP catalogue", () => {
  it("lists the five types in gallery order with their stored names", () => {
    expect(providers.map((p) => p.id)).toEqual(["keycloak", "okta", "auth0", "azure", "others"]);
    expect(providers.map((p) => p.name)).toEqual(["Keycloak", "Okta", "Auth0", "Azure", "Others"]);
    expect(providers.map((p) => p.label)).toEqual([
      "Keycloak",
      "Okta",
      "Auth0",
      "Microsoft Entra ID (Azure AD)",
      "Others",
    ]);
  });

  it("points at the pinned Keycloak SVG and the existing, unchanged PNGs", () => {
    expect(Object.fromEntries(providers.map((p) => [p.id, p.imageSrc]))).toEqual({
      keycloak: "/assets/images/keycloak-icon-color.svg",
      okta: "/assets/images/okta_symbol.png",
      auth0: "/assets/images/auth0.png",
      azure: "/assets/images/azure.png",
      others: "",
    });
  });

  it("puts only the two black marks, Okta and Auth0, on a white backing", () => {
    expect(providers.filter((p) => p.lightTile).map((p) => p.id)).toEqual(["okta", "auth0"]);
  });

  it("has no dark-variant logo field", () => {
    for (const p of providers) expect(p).not.toHaveProperty("imageSrcDark");
  });

  it("gives every type a translated description", () => {
    expect(providers.map((p) => p.description)).toEqual([
      "Trust access tokens issued by a Keycloak realm.",
      "Trust access tokens issued by an Okta authorization server.",
      "Trust access tokens issued by an Auth0 tenant.",
      "Trust access tokens issued by Microsoft Entra ID (Azure AD).",
      "Trust access tokens from any other OIDC or JWT issuer.",
    ]);
  });

  it("refers only to logo files that exist under client/public", () => {
    const publicRoot = path.resolve(__dirname, "../../../../../public");
    for (const p of providers.filter((entry) => entry.imageSrc)) {
      expect(fs.existsSync(path.join(publicRoot, p.imageSrc)), p.imageSrc).toBe(true);
    }
  });
});

describe("findExternalIdp", () => {
  it("matches a stored name regardless of case", () => {
    expect(findExternalIdp("okta")?.id).toBe("okta");
    expect(findExternalIdp("KEYCLOAK")?.id).toBe("keycloak");
    expect(findExternalIdp("Azure")?.id).toBe("azure");
  });

  it("finds nothing for unknown, blank or missing names", () => {
    expect(findExternalIdp("Ping")).toBeUndefined();
    expect(findExternalIdp("")).toBeUndefined();
    expect(findExternalIdp(null)).toBeUndefined();
    expect(findExternalIdp(undefined)).toBeUndefined();
  });
});

describe("externalIdpLabel", () => {
  it("shows the catalogue label for a catalogue name", () => {
    expect(externalIdpLabel("Azure")).toBe("Microsoft Entra ID (Azure AD)");
    expect(externalIdpLabel("okta")).toBe("Okta");
    expect(externalIdpLabel("Others")).toBe("Others");
  });

  it("shows a name outside the catalogue exactly as stored", () => {
    expect(externalIdpLabel("Ping")).toBe("Ping");
  });

  it("names a blank provider Others", () => {
    expect(externalIdpLabel("")).toBe("Others");
    expect(externalIdpLabel("   ")).toBe("Others");
    expect(externalIdpLabel(undefined)).toBe("Others");
  });
});

describe("groupByCatalogue", () => {
  it("places every provider exactly once, under its type, in input order", () => {
    const list = [
      { key: "kc-main", providerName: "Keycloak" },
      { key: "okta-a", providerName: "okta" },
      { key: "entra-1", providerName: "Azure" },
      { key: "legacy", providerName: "Ping" },
      { key: "misc", providerName: "Others" },
      { key: "blank", providerName: " " },
    ];

    const groups = groupByCatalogue(list);

    expect(Object.keys(groups)).toEqual(["keycloak", "okta", "auth0", "azure", "others"]);
    expect(groups.keycloak.map((p) => p.key)).toEqual(["kc-main"]);
    expect(groups.okta.map((p) => p.key)).toEqual(["okta-a"]);
    expect(groups.auth0).toEqual([]);
    expect(groups.azure.map((p) => p.key)).toEqual(["entra-1"]);
    expect(groups.others.map((p) => p.key)).toEqual(["legacy", "misc", "blank"]);
    expect(Object.values(groups).flat()).toHaveLength(list.length);
  });

  it("returns all five empty groups for an empty list", () => {
    expect(groupByCatalogue([])).toEqual({
      keycloak: [],
      okta: [],
      auth0: [],
      azure: [],
      others: [],
    });
  });
});
