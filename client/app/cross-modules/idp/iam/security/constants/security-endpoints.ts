import { API_BASES } from "@/constants/endpoint.constant";

const SECURITY_SUBPATH = "/security";

export const SECURITY_ENDPOINTS = {
  SUMMARY: `${API_BASES.IAM}${SECURITY_SUBPATH}/summary`,
  SESSIONS: `${API_BASES.IAM}${SECURITY_SUBPATH}/sessions`,
  SESSION_DETAILS: `${API_BASES.IAM}${SECURITY_SUBPATH}/sessions/{sessionId}`,
  REVOKE_SESSION: `${API_BASES.IAM}${SECURITY_SUBPATH}/sessions/{sessionId}/revoke`,
  REVOKE_USER_SESSIONS: `${API_BASES.IAM}${SECURITY_SUBPATH}/users/{userId}/sessions/revoke`,
  REVOKE_REFRESH_TOKEN: `${API_BASES.IAM}${SECURITY_SUBPATH}/revoke/refresh-tokens/{tokenId}`,
  ACTIVITY: `${API_BASES.IAM}${SECURITY_SUBPATH}/activity`,
} as const;
