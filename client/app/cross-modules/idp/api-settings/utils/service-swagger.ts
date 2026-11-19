import { getAreaSwaggerUrl, isApiArea } from "@/lib/area-swagger";
import { getRuntimeEnv, RuntimeKey } from "@/lib/runtime-env";

/**
 * Services whose base URL is configured through a `BLOCKS_<NAME>_BASE_URL`
 * runtime variable. The endpoint's `service` (the permission ResourceGroup, e.g.
 * "blocks-iam") maps onto these names once the "blocks-" prefix is stripped.
 */
const SERVICES_WITH_BASE_URL = [
  "IAM",
  "LOCALIZATION",
  "AGENTS",
  "DATA",
  "OS",
  "UTILITIES",
  "LOGIC",
  "MONITOR",
  "RELEASE",
  "STUDIO",
] as const;

const trimTrailingSlash = (value: string) => value.replace(/\/+$/, "");

const isAbsoluteUrl = (value: string) => /^https?:\/\//i.test(value);

/**
 * Resolves the origin a service is served from: the endpoint's own `baseUrl`
 * when the backend provides an absolute one, otherwise the configured runtime
 * base URL for that service. Returns "" when the service is unknown.
 */
export const getServiceBaseUrl = (service: string, baseUrl?: string): string => {
  if (baseUrl && isAbsoluteUrl(baseUrl)) return trimTrailingSlash(baseUrl);

  const name = service
    .trim()
    .toUpperCase()
    .replace(/^BLOCKS[-_]/, "")
    .replace(/-/g, "_");

  const isKnown = (SERVICES_WITH_BASE_URL as readonly string[]).includes(name);
  if (!isKnown) return "";

  return trimTrailingSlash(getRuntimeEnv(`BLOCKS_${name}_BASE_URL` as RuntimeKey));
};

/**
 * Swagger UI URL for a service, or "" when its base URL cannot be resolved. The five areas this
 * app's Api serves (os, data, logic, localization, monitor) open its own Swagger UI on the area's
 * document, whatever base URL the endpoint carries (it can still name the old service host).
 */
export const getServiceSwaggerUrl = (service: string, baseUrl?: string): string => {
  const area = service.trim().toLowerCase().replace(/^blocks[-_]/, "");
  if (isApiArea(area)) return getAreaSwaggerUrl(area);

  const base = getServiceBaseUrl(service, baseUrl);
  return base ? `${base}/swagger/index.html` : "";
};
