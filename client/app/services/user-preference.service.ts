import { http } from "@/lib/http/http-client";
import { getRuntimeEnv } from "@/lib/runtime-env";

const USER_PREFERENCE_SUBPATH = "/UserPreference";

export const USER_PREFERENCE_ENDPOINTS = {
  GET: `/api${USER_PREFERENCE_SUBPATH}/Get`,
  SAVE: `/api${USER_PREFERENCE_SUBPATH}/Save`,
} as const;

/**
 * The keys the server accepts (`UserPreferenceKeys` on the server); each is one of the
 * signed-in user's own settings. `language-view:{tenantId}` is the Localization table's view
 * for one project.
 */
export type UserPreferenceKey = "sidebar-layout" | `language-view:${string}`;

export interface UserPreferenceResponse {
  key: string;
  /** The saved JSON, as saved; null when the user has never saved this key. */
  value: string | null;
}

const preferenceUrl = (endpoint: string): string => {
  const baseUrl = getRuntimeEnv("BLOCKS_OS_BASE_URL").trim().replace(/\/+$/, "");
  if (!baseUrl) {
    throw new Error("BLOCKS_OS_BASE_URL is required for user preferences.");
  }
  return `${baseUrl}${endpoint}`;
};

/**
 * The signed-in user's own settings, kept on the blocks-os server as JSON strings by key so
 * they follow the person across browsers and machines. The server scopes every call to the
 * caller, so there is no user id to pass. Same endpoints the console's sidebar layout uses.
 */
export class UserPreferenceService {
  async get(key: UserPreferenceKey): Promise<string | null> {
    const url = `${preferenceUrl(USER_PREFERENCE_ENDPOINTS.GET)}?key=${encodeURIComponent(key)}`;
    const response = await http.get<UserPreferenceResponse>(url, undefined, { absoluteUrl: true });
    return response?.value ?? null;
  }

  async save(key: UserPreferenceKey, value: string): Promise<unknown> {
    const url = preferenceUrl(USER_PREFERENCE_ENDPOINTS.SAVE);
    return http.post(url, { key, value }, undefined, { absoluteUrl: true });
  }
}

export const userPreferenceService = new UserPreferenceService();
