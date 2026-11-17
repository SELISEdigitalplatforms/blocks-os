import { getRuntimeEnv } from "@/lib/http-client";

/**
 * Path prefixes of the logic console's endpoint constants. Each is relative to the client the service calls it with, so
 * the path after the base is the one the old logic console called after `/api`:
 *
 * - `WORKFLOW`, `LOGIC`: `api.logic` (base `/api/logic`), so `${API_BASES.WORKFLOW}/Workflow/GetAll` is requested as
 *   `/api/logic/Workflow/GetAll` (the old logic host served `/api/Workflow/GetAll`).
 * - `DATA`: `api.data` (base `/api/data`); `OS`: `api.os` (base `/api/os`).
 * - `AGENTS`: the agents service, `externalClient("agents")`, whose base is `BLOCKS_AGENTS_BASE_URL`; its paths keep `/api`.
 */
export const API_BASES = {
  WORKFLOW: "",
  LOGIC: "",
  DATA: "",
  OS: "",
  AGENTS: "/api",
} as const;

/**
 * The logic area's absolute URL on this console's own origin (`<origin>/api/logic`): what the console shows to a person who has to
 * call it (the webhook trigger's URLs). The old logic console showed `<origin>/api`.
 */
export const logicApiUrl = (): string =>
  `${typeof window === "undefined" ? "" : window.location.origin}/api/logic`;

/** The agents service's API root (`<BLOCKS_AGENTS_BASE_URL>/api`), saved into an AI agent node's parameters. */
export const agentsApiUrl = (): string => `${getRuntimeEnv("BLOCKS_AGENTS_BASE_URL") || ""}/api`;
