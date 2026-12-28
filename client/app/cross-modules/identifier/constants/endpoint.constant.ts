import { API_BASES } from "@/constants/endpoint.constant";

// ─── People endpoints ─────────────────────────────────────────────────────────

const PEOPLE_SUBPATH = "/People";

export const PEOPLE_ENDPOINTS = {
  CONFIRM_INVITATION: `/api${PEOPLE_SUBPATH}/ConfirmInvitation`,
  GETS: `/api${PEOPLE_SUBPATH}/Gets`,
  INVITE: `/api${PEOPLE_SUBPATH}/Invite`,
  RESEND_INVITATION: `/api${PEOPLE_SUBPATH}/ResendInvitation`,
  REMOVE_ACCESS: `/api${PEOPLE_SUBPATH}/RemoveAccess`,
  SIGNUP: `/api${PEOPLE_SUBPATH}/Signup`,
  TRANSFER_OWNERSHIP: `/api${PEOPLE_SUBPATH}/TransferOwnerShip`,

  // ── Project access (owner / contributor grants) ─────────────────────────────
  /** The caller's own grants for a project group. Drives the route gate and the sidebar. */
  GET_MY_ACCESS: `/api${PEOPLE_SUBPATH}/GetMyAccess`,
  /** Replaces a member's grants. Owner only. */
  SAVE_ACCESS_POLICY: `/api${PEOPLE_SUBPATH}/SaveAccessPolicy`,
} as const;

// ─── Project access endpoints (the owner's screen, SPEC36) ───────────────────

const PROJECT_ACCESS_SUBPATH = "/ProjectAccess";

export const PROJECT_ACCESS_ENDPOINTS = {
  /** Everything that can be granted in the project's environments. Owner only. */
  FEATURES: `/api${PROJECT_ACCESS_SUBPATH}/Features`,
  /** Saves a person's project page and environment grants. Owner only. */
  SAVE: `/api${PROJECT_ACCESS_SUBPATH}/Save`,
  /** The project's access history (SPEC38). Owner only. */
  HISTORY: `/api${PROJECT_ACCESS_SUBPATH}/History`,
} as const;

// ─── Project endpoints ────────────────────────────────────────────────────────

const PROJECT_SUBPATH = "/Project";

export const PROJECT_ENDPOINTS = {
  GETS: `/api${PROJECT_SUBPATH}/Gets`,
  GET: `/api${PROJECT_SUBPATH}/Get`,
  CREATE: `/api${PROJECT_SUBPATH}/Create`,
  UPDATE_PROJECT: `/api${PROJECT_SUBPATH}/UpdateProject`,
  UPDATE_PROJECT_GROUP: `/api${PROJECT_SUBPATH}/UpdateProjectGroup`,
  /** @deprecated Renamed to UPDATE_PROJECT_GROUP. */
  UPDATE_TENANT_GROUP: `/api${PROJECT_SUBPATH}/UpdateTenantGroup`,
  DISABLE: `/api${PROJECT_SUBPATH}/Disable`,
  GET_PROJECT_STATUS: `/api${PROJECT_SUBPATH}/GetProjectStatus`,
  RESTORE: `/api${PROJECT_SUBPATH}/Restore`,

  GET_ASSET: `/api${PROJECT_SUBPATH}/GetAsset`,
  ADD_ASSET: `/api${PROJECT_SUBPATH}/AddAsset`,
  DELETE_ASSET: `/api${PROJECT_SUBPATH}/DeleteAsset`,
  UPDATE_TOKEN_VALIDATION: `/api${PROJECT_SUBPATH}/UpdateTokenValidationParameters`,
  GET_TOKEN_VALIDATION: `/api${PROJECT_SUBPATH}/GetTokenValidationParameters`,
  ADD_JWT_CLAIM: `/api${PROJECT_SUBPATH}/AddJwtClaim`,
  GET_JWT_CLAIMS: `/api${PROJECT_SUBPATH}/GetThirdPartyJWTClaims`,
  SAVE_JWT_CLAIMS: `/api${PROJECT_SUBPATH}/SaveThirdPartyJWTClaims`,
  GET_THIRD_PARTY_JWT_PROVIDERS: `/api${PROJECT_SUBPATH}/GetThirdPartyJwtProviders`,
  SAVE_THIRD_PARTY_JWT_PROVIDER: `/api${PROJECT_SUBPATH}/SaveThirdPartyJwtProvider`,
  DELETE_THIRD_PARTY_JWT_PROVIDER: `/api${PROJECT_SUBPATH}/DeleteThirdPartyJwtProvider`,
  UPDATE_THIRD_PARTY_JWT_ENABLED: `/api${PROJECT_SUBPATH}/UpdateThirdPartyJwtEnabled`,
} as const;

// ─── Domain endpoints ─────────────────────────────────────────────────────────

const DOMAIN_SUBPATH = "/Domain";

export const DOMAIN_ENDPOINTS = {
  CONFIGURE: `/api${DOMAIN_SUBPATH}/Configure`,
  SETUP_GUIDE: `/api${DOMAIN_SUBPATH}/SetupGuide`,
  CONFIGURE_STREAM: `/api${DOMAIN_SUBPATH}/ConfigureStream`,
  CERTIFICATES: `/api${DOMAIN_SUBPATH}/Certificates`,
  RECHECK_CERTIFICATES: `/api${DOMAIN_SUBPATH}/RecheckCertificates`,
} as const;

// ─── Migration endpoints ──────────────────────────────────────────────────────

const MIGRATION_SUBPATH = "/Migration";

export const MIGRATION_ENDPOINTS = {
  REVIEW: `${API_BASES.OS}${MIGRATION_SUBPATH}/Review`,
  MIGRATE: `${API_BASES.OS}${MIGRATION_SUBPATH}/Migrate`,
  VERIFY: `${API_BASES.OS}${MIGRATION_SUBPATH}/Verify`,
  GET_STATUS: `${API_BASES.OS}${MIGRATION_SUBPATH}/GetMigrationStatus`,
  GET_MIGRATIONS: `${API_BASES.OS}${MIGRATION_SUBPATH}/GetMigrations`,
} as const;

// ─── Subscription endpoints ───────────────────────────────────────────────────

const SUBSCRIPTION_SUBPATH = "/Subscription";

export const SUBSCRIPTION_ENDPOINTS = {
  GETS: `/api${SUBSCRIPTION_SUBPATH}/Gets`,
} as const;

// ─── Service Registry endpoints ───────────────────────────────────────────────

const SERVICE_SUBPATH = "/Service";

export const SERVICE_REGISTRY_ENDPOINTS = {
  REGISTER: `/api${SERVICE_SUBPATH}/Register`,
  GET_ALL: `/api${SERVICE_SUBPATH}/GetAll`,
} as const;

// ─── Cloud Build endpoints ────────────────────────────────────────────────────

// const BUILD_SUBPATH = "/build";

export const CLOUD_BUILD_ENDPOINTS = {
  REPOS_LIST: `${API_BASES.OS}/Release/GetReposList`,
  REPO_UPDATE: `${API_BASES.OS}/Release/UpdateRepoDomain`,
} as const;
