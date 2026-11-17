import { refreshOidcSession } from "@/lib/auth/refresh-oidc-session";

/** Refreshes the IAM session before a localization call; one shared refresh (see `refreshOidcSession`). */
export const ensureLocalizationSession = (): Promise<void> =>
  typeof window === "undefined" ? Promise.resolve() : refreshOidcSession();
