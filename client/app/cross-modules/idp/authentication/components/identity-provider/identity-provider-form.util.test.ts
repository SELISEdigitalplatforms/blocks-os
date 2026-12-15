import { describe, expect, it } from "vitest";
import {
  addRedirectUriToList,
  buildIdentityProviderPayload,
  buildSocialLoginRedirectUri,
  deriveProtocol,
  domainError,
  isValidEmailDomain,
  MAX_PROVIDER_DOMAINS,
  normalizeEmailDomain,
  splitDomainServerErrors,
  getSocialLoginRedirectUri,
  hasRedirectUri,
  isDisplayNameTaken,
  isValidMicrosoftTenant,
  microsoftDiscoveryUrl,
  microsoftTenantOf,
  suggestDisplayName,
} from "./identity-provider-form.util";
import { IdentityProvider } from "@blocks-idp/authentication/models/identity-provider.model";

const editedProvider: IdentityProvider = {
  itemId: "c5646e6f-d67a-4b03-9c44-d820a04b8ec2",
  provider: "ddd",
  providerType: "blocks-oidc",
  protocol: "oidc",
  displayName: "",
  clientId: "dfasdf",
  clientSecret: "fda",
  tokenEndpointAuthMethod: "client_secret_basic",
  scope: "openid",
  redirectUris: ["https://example.com/callback"],
  isActive: true,
  requirePkce: false,
  initialRoles: [],
  initialPermissions: [],
};

describe("deriveProtocol", () => {
  it("keeps existing protocol when present", () => {
    expect(deriveProtocol("blocks-oidc", "oidc")).toBe("oidc");
  });

  it("defaults blocks-oidc to oidc", () => {
    expect(deriveProtocol("blocks-oidc")).toBe("oidc");
  });

  it("defaults social to oidc", () => {
    expect(deriveProtocol("social")).toBe("oidc");
  });
});

describe("buildIdentityProviderPayload", () => {
  it("merges fetched provider data and keeps protocol on edit", () => {
    const payload = buildIdentityProviderPayload({
      values: {
        displayName: "",
        providerType: "",
        provider: "",
        clientId: "",
        clientSecret: "",
        wellKnownUrl: "",
        audience: "",
      },
      cleanedUris: ["https://example.com/callback"],
      selectedRoles: [],
      selectedPermissions: [],
      scopes: [],
      requirePkce: false,
      blocksOidcWellKnownUrl: "https://tenant/.well-known/openid-configuration",
      editedProvider,
      editId: editedProvider.itemId,
      isEditing: true,
    });

    expect(payload.provider).toBe("ddd");
    expect(payload.providerType).toBe("blocks-oidc");
    expect(payload.protocol).toBe("oidc");
    expect(payload.clientId).toBe("dfasdf");
    // The stored secret is never echoed back: empty means "keep it" on the server.
    expect(payload.clientSecret).toBe("");
    expect(payload.itemId).toBe(editedProvider.itemId);
  });

  it("includes protocol on create", () => {
    const payload = buildIdentityProviderPayload({
      values: {
        displayName: "My Provider",
        providerType: "blocks-oidc",
        provider: "my-provider",
        clientId: "client-id",
        clientSecret: "secret",
        wellKnownUrl: "",
        audience: "",
      },
      cleanedUris: ["https://example.com/callback"],
      selectedRoles: [],
      selectedPermissions: [],
      scopes: [],
      requirePkce: false,
      blocksOidcWellKnownUrl: "https://tenant/.well-known/openid-configuration",
      isEditing: false,
    });

    expect(payload.protocol).toBe("oidc");
    expect(payload.providerType).toBe("blocks-oidc");
    expect(payload.clientId).toBe("client-id");
  });
});

describe("social login redirect URI helpers", () => {
  const URI = "https://a/cb";
  const IAM = "https://iam.test";
  it("builds the IAM login page redirect URI and trims trailing slashes from the base", () => {
    expect(buildSocialLoginRedirectUri(`${IAM}//`, "google", "t1")).toBe(
      "https://iam.test/oidc/google/callback/t1",
    );
  });

  it.each([
    ["", "google", "t1"],
    [IAM, "", "t1"],
    [IAM, "google", ""],
  ])("returns empty when a part is missing (%s, %s, %s)", (base, provider, tenant) => {
    expect(buildSocialLoginRedirectUri(base, provider, tenant)).toBe("");
  });

  it("is empty for a non-social provider type", () => {
    expect(getSocialLoginRedirectUri(IAM, "byos", "google", "t1")).toBe("");
    expect(getSocialLoginRedirectUri(IAM, "social", "google", "t1")).toBe(
      "https://iam.test/oidc/google/callback/t1",
    );
  });

  it("matches exactly after trimming, case-sensitive", () => {
    expect(hasRedirectUri([` ${URI} `], URI)).toBe(true);
    expect(hasRedirectUri([URI.toUpperCase()], URI)).toBe(false);
    expect(hasRedirectUri([`${URI}/`], URI)).toBe(false);
    expect(hasRedirectUri(undefined, URI)).toBe(false);
    expect(hasRedirectUri([URI], "")).toBe(false);
  });

  it("fills the first empty row, else appends, and never duplicates", () => {
    expect(addRedirectUriToList(["https://x", ""], "https://a")).toEqual([
      "https://x",
      "https://a",
    ]);
    expect(addRedirectUriToList(["https://x"], "https://a")).toEqual(["https://x", "https://a"]);
    expect(addRedirectUriToList(["https://a"], "https://a")).toEqual(["https://a"]);
  });
});

describe("Microsoft tenant", () => {
  const TENANT_URL =
    "https://login.microsoftonline.com/contoso.onmicrosoft.com/v2.0/.well-known/openid-configuration";
  const COMMON_URL =
    "https://login.microsoftonline.com/common/v2.0/.well-known/openid-configuration";

  it("builds and reads back a tenant discovery URL", () => {
    expect(microsoftDiscoveryUrl("contoso.onmicrosoft.com")).toBe(TENANT_URL);
    expect(microsoftTenantOf(TENANT_URL)).toBe("contoso.onmicrosoft.com");
  });

  it("reads no tenant from common or from any other URL", () => {
    expect(microsoftTenantOf(COMMON_URL)).toBe("");
    expect(microsoftTenantOf("https://accounts.google.com/.well-known/openid-configuration")).toBe(
      "",
    );
    expect(microsoftTenantOf(undefined)).toBe("");
  });

  it("accepts a directory id or a domain and nothing else", () => {
    expect(isValidMicrosoftTenant("8b1d2c3e-0000-4e72-9a7f-000000000001")).toBe(true);
    expect(isValidMicrosoftTenant("contoso.onmicrosoft.com")).toBe(true);
    expect(isValidMicrosoftTenant("")).toBe(true);
    expect(isValidMicrosoftTenant("contoso/evil")).toBe(false);
    expect(isValidMicrosoftTenant("con toso")).toBe(false);
  });

  const microsoftValues = {
    displayName: "Contoso staff",
    providerType: "social",
    provider: "microsoft",
    clientId: "ms-client",
    clientSecret: "secret",
  };
  const build = (tenant: string, isEditing: boolean) =>
    buildIdentityProviderPayload({
      values: { ...microsoftValues, tenant },
      cleanedUris: ["https://app.example.com/cb"],
      selectedRoles: [],
      selectedPermissions: [],
      scopes: ["openid"],
      requirePkce: false,
      blocksOidcWellKnownUrl: "",
      editedProvider: isEditing
        ? {
            ...editedProvider,
            providerType: "social",
            provider: "microsoft",
            wellKnownUrl: TENANT_URL,
          }
        : undefined,
      editId: isEditing ? editedProvider.itemId : undefined,
      isEditing,
    });

  it("sends the tenant as its discovery URL", () => {
    expect(build("contoso.onmicrosoft.com", false).wellKnownUrl).toBe(TENANT_URL);
  });

  it("sends nothing for a new entry without a tenant, and common when a saved one is cleared", () => {
    expect(build("", false).wellKnownUrl).toBe("");
    expect(build("", true).wellKnownUrl).toBe(COMMON_URL);
  });
});

describe("display names of several entries", () => {
  const entries = [
    {
      ...editedProvider,
      itemId: "g1",
      provider: "google",
      providerType: "social",
      displayName: "Google",
    },
    {
      ...editedProvider,
      itemId: "g2",
      provider: "google",
      providerType: "social",
      displayName: "Staff",
    },
    {
      ...editedProvider,
      itemId: "m1",
      provider: "microsoft",
      providerType: "social",
      displayName: "Staff",
    },
  ];

  it("treats a name as taken only within the same provider, ignoring case and spaces", () => {
    expect(isDisplayNameTaken(entries, "google", " staff ")).toBe(true);
    expect(isDisplayNameTaken(entries, "microsoft", "Google")).toBe(false);
    expect(isDisplayNameTaken(entries, "google", "Customers")).toBe(false);
  });

  it("does not count the entry being edited", () => {
    expect(isDisplayNameTaken(entries, "google", "Staff", "g2")).toBe(false);
  });

  it("suggests the provider's own name only while it is free", () => {
    expect(suggestDisplayName(entries, "microsoft", "Microsoft")).toBe("Microsoft");
    expect(suggestDisplayName(entries, "google", "Google")).toBe("");
    expect(suggestDisplayName(entries, "google", undefined)).toBe("");
  });
});

// #414 §6.1 (story #409 rule 3): email domains on social entries.
describe("normalizeEmailDomain and domainError (#414 H2, C1-C3)", () => {
  const check = (typed: string, current: string[] = []) => {
    const domain = normalizeEmailDomain(typed);
    return { domain, error: domainError(domain, current) };
  };

  it("Ex 1: trims, lower-cases, drops one trailing dot and converts IDN to punycode", () => {
    expect(check("  SeliseGroup.COM ")).toEqual({ domain: "selisegroup.com", error: null });
    expect(check("müller.de")).toEqual({ domain: "xn--mller-kva.de", error: null });
    expect(check("example.com.")).toEqual({ domain: "example.com", error: null });
    expect(check("  E2E-409.Example.COM. ")).toEqual({
      domain: "e2e-409.example.com",
      error: null,
    });
  });

  it.each([
    "@selisegroup.com",
    "https://x.com",
    "x.com/a",
    "x.com:443",
    "*.x.com",
    "localhost",
    "10.0.0.1",
    "a_b.com",
    "a%41.com",
    "example.123",
    "1.2.3",
    "a b.com",
    "-a.com",
    "a-.com",
    "a..com",
    "example.com..",
    `${"a".repeat(64)}.com`,
  ])("Ex 2 / C1: refuses %s as invalid", (typed) => {
    expect(check(typed).error).toBe("invalid");
  });

  it("C1: accepts a 63-character label and refuses a 64-character one", () => {
    expect(check(`${"a".repeat(63)}.com`).error).toBeNull();
    expect(check(`${"a".repeat(64)}.com`).error).toBe("invalid");
  });

  it("C1: accepts a 253-character domain and refuses a 254-character one", () => {
    const label = "a".repeat(63);
    const d253 = `${label}.${label}.${label}.${"b".repeat(57)}.com`;
    const d254 = `${label}.${label}.${label}.${"b".repeat(58)}.com`;
    expect(d253).toHaveLength(253);
    expect(d254).toHaveLength(254);
    expect(isValidEmailDomain(d253)).toBe(true);
    expect(isValidEmailDomain(d254)).toBe(false);
  });

  it("C2: a normalised duplicate is refused as duplicate", () => {
    expect(check("A.com", ["a.com"])).toEqual({ domain: "a.com", error: "duplicate" });
  });

  it("C3: the 51st valid domain is refused by the limit of 50", () => {
    const fifty = Array.from({ length: MAX_PROVIDER_DOMAINS }, (_, i) => `d${i}.example.com`);
    expect(MAX_PROVIDER_DOMAINS).toBe(50);
    expect(check("new.example.com", fifty.slice(0, 49)).error).toBeNull();
    expect(check("new.example.com", fifty).error).toBe("limit");
  });
});

describe("splitDomainServerErrors (#414 C5)", () => {
  it("Ex 3: domain keys go to the field (any casing), others stay for the toast", () => {
    expect(
      splitDomainServerErrors({
        "Domains[1]": "is not a valid domain",
        domains: ["too many", "domains"],
        DisplayName: "x",
      }),
    ).toEqual({
      domainErrors: [
        { index: 1, message: "is not a valid domain" },
        { index: null, message: "too many, domains" },
      ],
      others: { DisplayName: "x" },
    });
  });

  it("leaves nothing for the toast when only domain keys came back", () => {
    expect(splitDomainServerErrors({ "Domains[0]": "bad" }).others).toBeNull();
  });

  it("ignores keys that only start like the domains key", () => {
    expect(splitDomainServerErrors({ DomainsCount: "x", "Domains[a]": "y" })).toEqual({
      domainErrors: [],
      others: { DomainsCount: "x", "Domains[a]": "y" },
    });
  });
});

describe("buildIdentityProviderPayload domains (#414 H3, H4, C4)", () => {
  const values = {
    displayName: "Contoso",
    providerType: "social",
    provider: "microsoft",
    clientId: "client-1",
    clientSecret: "",
    wellKnownUrl: "",
    audience: "",
    tenant: "",
  };
  const base = {
    cleanedUris: ["https://iam.test/oidc/microsoft/callback/t1"],
    selectedRoles: [],
    selectedPermissions: [],
    scopes: [],
    requirePkce: false,
    blocksOidcWellKnownUrl: "",
  };
  const socialRead: IdentityProvider = {
    ...editedProvider,
    provider: "microsoft",
    providerType: "social",
    domains: ["a.com", "b.com"],
  };

  it("H3: a new social entry sends its chips in order", () => {
    const payload = buildIdentityProviderPayload({
      ...base,
      values,
      isEditing: false,
      domains: ["selisegroup.com", "xn--mller-kva.de", "example.com"],
    });
    expect(payload.domains).toEqual(["selisegroup.com", "xn--mller-kva.de", "example.com"]);
  });

  it("H3: a new social entry without chips sends []", () => {
    const payload = buildIdentityProviderPayload({ ...base, values, isEditing: false });
    expect(payload.domains).toEqual([]);
  });

  it("H4: an update sends the full chip list, not the read one, and [] after removing all", () => {
    const edit = (domains: string[]) =>
      buildIdentityProviderPayload({
        ...base,
        values,
        isEditing: true,
        editedProvider: socialRead,
        editId: socialRead.itemId,
        domains,
      });
    expect(edit(["b.com"]).domains).toEqual(["b.com"]);
    expect(edit([]).domains).toEqual([]);
  });

  it("C4: a BYOS or Blocks OIDC entry never sends the key, even when the read had domains", () => {
    for (const providerType of ["byos", "blocks-oidc"]) {
      const read = { ...editedProvider, providerType, domains: [] };
      const updated = buildIdentityProviderPayload({
        ...base,
        values: { ...values, providerType },
        isEditing: true,
        editedProvider: read,
        editId: read.itemId,
        domains: ["a.com"],
      });
      expect("domains" in updated).toBe(false);
      const created = buildIdentityProviderPayload({
        ...base,
        values: { ...values, providerType },
        isEditing: false,
        domains: ["a.com"],
      });
      expect("domains" in created).toBe(false);
    }
    // The read object itself is left as it was.
    expect(socialRead.domains).toEqual(["a.com", "b.com"]);
  });
});
