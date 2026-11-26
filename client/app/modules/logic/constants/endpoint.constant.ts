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
