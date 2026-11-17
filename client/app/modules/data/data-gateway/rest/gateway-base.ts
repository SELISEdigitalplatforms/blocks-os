import { GATEWAY_ENDPOINTS } from "@/modules/data/data-gateway/constants/endpoint.constant";

/**
 * Absolute gateway base, without a trailing slash: the console's own origin and the data area, `/api/data/gateway`
 * (the old data host served it at `/api/gateway`). Kept apart from the HTTP client so callers can use it alone.
 */
export function gatewayBaseUrl(): string {
  const origin = window.location.origin.replace(/\/+$/, "");
  return `${origin}/api/data${GATEWAY_ENDPOINTS.EXECUTE}`;
}
