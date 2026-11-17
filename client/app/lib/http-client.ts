import { getRuntimeEnv, type RuntimeKey } from "@/lib/runtime-env";
import { HttpClient } from "@seliseblocks/genesis-os/lib";
import {
  createHttpFailureReporter,
  getRollbar,
} from "@seliseblocks/genesis-os/observability";
import { SERVICE_NAME } from "@/constants/service.constant";

export type { HttpClient };

export type Area = "os" | "data" | "logic" | "localization" | "monitor";
export type ExternalName = "iam" | "release" | "studio" | "utilities" | "agents";

const AREAS: Area[] = ["os", "data", "logic", "localization", "monitor"];

// Only failures that never reached the server (API unreachable, DNS, CORS, TLS) are reported. Anything
// with an HTTP status is left alone: a 4xx is a business outcome the UI surfaces, and a 5xx is
// reported server-side with a real stack trace.
const reportFailure = () => createHttpFailureReporter(getRollbar({ service: SERVICE_NAME }));

const sameOrigin = (): string => {
  const origin = typeof window === "undefined" ? "" : window.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

const createClient = (baseURL: string): HttpClient =>
  new HttpClient({
    baseURL,
    blocksKey: getRuntimeEnv("BLOCKS_X_BLOCKS_KEY") || "",
    onError: reportFailure(),
  });

/** One client per backend area. Same origin as the console, base `/api/<area>`. */
export const api = Object.fromEntries(
  AREAS.map((area) => [area, createClient(`${sameOrigin()}/api/${area}`)]),
) as Record<Area, HttpClient>;

/** Client for a Blocks service hosted elsewhere; base URL from `BLOCKS_<NAME>_BASE_URL`. */
export function externalClient(name: ExternalName): HttpClient {
  const key = `BLOCKS_${name.toUpperCase()}_BASE_URL` as RuntimeKey;
  return createClient(getRuntimeEnv(key) || "");
}

export { getRuntimeEnv };
