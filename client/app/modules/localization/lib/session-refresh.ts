import { refreshOidcSession } from "@/lib/auth/refresh-oidc-session";

/** Refreshes the IAM session before a localization call; one shared refresh (see `refreshOidcSession`). */
export const ensureLocalizationSession = async (): Promise<void> => {
  if (typeof window === "undefined") return;
  return refreshOidcSession();
};
