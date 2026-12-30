export type IdentityProviderType = "oidc" | "oauth2" | "saml" | "ldap" | "social" | (string & {});

export type Protocol = "oidc" | "saml" | (string & {});

export type TokenEndpointAuthMethod = "client_secret_basic" | "client_secret_post" | "none";

export interface IdentityProvider {
  itemId?: string;
  provider: string;
  displayName: string;
  description?: string;
  providerType: IdentityProviderType;
  protocol?: Protocol;
  tokenEndpointAuthMethod: TokenEndpointAuthMethod;
  clientId: string;
  /** Write-only. Reads always return it empty; on update, empty keeps the stored secret. */
  clientSecret: string;
  issuer?: string | null;
  authorizationUrl?: string | null;
  tokenUrl?: string | null;
  userInfoUrl?: string | null;
  wellKnownUrl?: string | null;
  redirectUris?: string[];
  redirectUri?: string[];
  scope?: string;
  responseType?: string | null;
  grantTypes?: string[];
  requirePkce?: boolean;
  isActive: boolean;
  audience?: string;
  initialRoles?: string[];
  initialPermissions?: string[];
  icon?: string | null;
  teamId?: string | null;
  keyId?: string | null;
  privateKey?: string | null;
  appleAudience?: string | null;
  createdDate?: string;
  lastUpdatedDate?: string;
  createdBy?: string;
  lastUpdatedBy?: string;
  language?: string | null;
  organizationId?: string;
  tags?: string[];
  /**
   * Social entries only: the email domains whose people are sent to this entry (story #409).
   * Reads return the stored, normalised list (absent or null on older IAM versions means none).
   * A social save sends the whole list; other types never send the key.
   */
  domains?: string[] | null;
}

export interface UpdateStatusRequest {
  isActive: boolean;
}

export interface IdentityProviderResponse {
  isSuccess: boolean;
  errors: Record<string, string[]> | null;
  data?: IdentityProvider;
}

export interface IdentityProvidersResponse {
  isSuccess: boolean;
  errors: Record<string, string[]> | null;
  data?: IdentityProvider[];
}

export interface DeleteIdentityProviderResponse {
  isSuccess: boolean;
  errors?: Record<string, string[]> | null;
}
