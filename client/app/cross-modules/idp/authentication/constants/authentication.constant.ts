import { tStatic } from "@seliseblocks/genesis-os";

const MODULE = "os.idp.auth";

/** Read-time translated labels (getters), so existing callers keep indexing by number. */
export const UserCreationType: Record<number, string> = {
  get 0() {
    return tStatic(MODULE, "AUTHENTICATION_CONSTANT.USER_CREATION_NONE");
  },
  get 1() {
    return tStatic(MODULE, "AUTHENTICATION_CONSTANT.USER_CREATION_PORTAL");
  },
  2: "API",
  get 3() {
    return tStatic(MODULE, "AUTHENTICATION_CONSTANT.USER_CREATION_SERVICE");
  },
  get 4() {
    return tStatic(MODULE, "AUTHENTICATION_CONSTANT.USER_CREATION_SOCIAL");
  },
};

/**
 * OAuth 2.0 grant types supported by the platform. The string values match
 * the values sent on the wire and stored in project configuration.
 */
export enum GRANT_TYPES {
  /** Resource Owner Password Credentials grant (username + password). */
  password = "password",
  /** Social / federated login (single sign-on via an external IdP). */
  social = "social",
  /** Client Credentials grant (machine-to-machine, no end user). */
  clientCredential = "client_credentials",
  /** Authorization Code grant with PKCE (standard OIDC web/mobile flow). */
  authorizationCode = "authorization_code",
}

export const GRANT_TYPES_OPTIONS: { id: GRANT_TYPES; label: string; value: string }[] = [
  {
    id: GRANT_TYPES.authorizationCode,
    get label() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.GRANT_AUTHORIZATION_CODE");
    },
    value: GRANT_TYPES.authorizationCode,
  },
  {
    id: GRANT_TYPES.clientCredential,
    get label() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.GRANT_CLIENT_CREDENTIAL");
    },
    value: GRANT_TYPES.clientCredential,
  },
];

// DEADCODE 2026-07-29: no references in client or e2e; commented pending review
// export const AuthenticationTabs: { id: string; label: string; value: string }[] = [
//   { id: "oidc-template", label: "OIDC template", value: "oidc-template" },
//   { id: "roles", label: "Roles", value: "roles" },
//   { id: "permissions", label: "Permissions", value: "permissions" },
//   // {
//   //   id: GRANT_TYPES.clientCredential,
//   //   label: "Client Credential",
//   //   value: GRANT_TYPES.clientCredential,
//   // },
// ];

// DEADCODE 2026-07-29: no references in client or e2e; commented pending review
// export const SecretManagementTabs: { id: string; label: string; value: string }[] = [
//   {
//     id: "my-secret",
//     label: "My Secret",
//     value: "my-secret",
//   },
//   {
//     id: "managed-services",
//     label: "My Services",
//     value: "my-services",
//   },
//   {
//     id: GRANT_TYPES.authorizationCode,
//     label: "OIDC",
//     value: GRANT_TYPES.authorizationCode,
//   },
//   {
//     id: GRANT_TYPES.social,
//     label: "SSO",
//     value: GRANT_TYPES.social,
//   },
//   {
//     id: "external-idp",
//     label: "External IdP",
//     value: "external-idp",
//   },
//   {
//     id: "captcha",
//     label: "Captcha",
//     value: "captcha",
//   },
//   {
//     id: "mfa",
//     label: "MFA",
//     value: "mfa",
//   },
//   {
//     id: "magic-url",
//     label: "Magic URL",
//     value: "magic-url",
//   },
//   {
//     id: "storage",
//     label: "Storage",
//     value: "storage",
//   },
//   {
//     id: "email",
//     label: "Email",
//     value: "email",
//   },
//   {
//     id: "notification",
//     label: "Notification",
//     value: "notification",
//   },
//   {
//     id: "ai-models",
//     label: "AI Models",
//     value: "ai-models",
//   },
// ];

export type ExternalIdpId = "keycloak" | "okta" | "auth0" | "azure" | "others";

/** One supported external IdP type, as the External IdP gallery, form and details view show it. */
export interface ExternalIdp {
  id: ExternalIdpId;
  /**
   * The value stored as `providerName`. Toasts and the API integration card show it as stored;
   * headings, entry rows and the dropdown show `label`.
   */
  name: string;
  label: string;
  description: string;
  /** Logo under `client/public`, used unchanged through `<img src>`; empty means the fallback icon. */
  imageSrc: string;
  /** The logo is a black mark, so it sits on a white backing that stays white in dark mode. */
  lightTile: boolean;
}

/**
 * The external IdP catalogue, in gallery order. Brand names are literal and not translated; labels
 * and descriptions that are ordinary text are read-time getters, like the other lists in this file.
 */
export const providers: readonly ExternalIdp[] = [
  {
    id: "keycloak",
    name: "Keycloak",
    label: "Keycloak",
    get description() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.EXTERNAL_IDP_KEYCLOAK_DESCRIPTION");
    },
    imageSrc: "/assets/images/keycloak-icon-color.svg",
    lightTile: false,
  },
  {
    id: "okta",
    name: "Okta",
    label: "Okta",
    get description() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.EXTERNAL_IDP_OKTA_DESCRIPTION");
    },
    imageSrc: "/assets/images/okta_symbol.png",
    lightTile: true,
  },
  {
    id: "auth0",
    name: "Auth0",
    label: "Auth0",
    get description() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.EXTERNAL_IDP_AUTH0_DESCRIPTION");
    },
    imageSrc: "/assets/images/auth0.png",
    lightTile: true,
  },
  {
    id: "azure",
    name: "Azure",
    label: "Microsoft Entra ID (Azure AD)",
    get description() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.EXTERNAL_IDP_AZURE_DESCRIPTION");
    },
    imageSrc: "/assets/images/azure.png",
    lightTile: false,
  },
  {
    id: "others",
    name: "Others",
    get label() {
      return tStatic(MODULE, "PROVIDER_FORM_MODAL.PROVIDER_OTHERS");
    },
    get description() {
      return tStatic(MODULE, "AUTHENTICATION_CONSTANT.EXTERNAL_IDP_OTHERS_DESCRIPTION");
    },
    imageSrc: "",
    lightTile: false,
  },
];

/** The catalogue entry whose stored name matches `name`, ignoring case. */
export const findExternalIdp = (name: string | null | undefined): ExternalIdp | undefined => {
  const wanted = name?.toLowerCase();
  return wanted ? providers.find((p) => p.name.toLowerCase() === wanted) : undefined;
};

/**
 * The name to show for a stored `providerName`: the catalogue label on a match, "Others" for a
 * blank name, and any other stored string exactly as stored.
 */
export const externalIdpLabel = (name: string | null | undefined): string => {
  const match = findExternalIdp(name);
  if (match) return match.label;
  if (!name?.trim()) return providers.find((p) => p.id === "others")?.label ?? "";
  return name;
};

/**
 * Groups providers under their catalogue type, keeping the input order within each type. A name
 * outside the catalogue (or a blank one) goes under "others"; every type is present, empty or not.
 */
export const groupByCatalogue = <T extends { providerName: string }>(
  list: readonly T[],
): Record<ExternalIdpId, T[]> => {
  const groups = Object.fromEntries(providers.map((p) => [p.id, [] as T[]])) as Record<
    ExternalIdpId,
    T[]
  >;
  for (const item of list) groups[findExternalIdp(item.providerName)?.id ?? "others"].push(item);
  return groups;
};
