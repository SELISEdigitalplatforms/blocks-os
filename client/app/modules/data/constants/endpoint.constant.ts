/**
 * Path prefixes of the data console's endpoint constants. Each is relative to the client the service calls it with:
 * `http` (`api.data`, base `/api/data`) for data endpoints, `http` of `lib/os-http` (`api.os`, base `/api/os`) for the os endpoints
 * the data console uses. So `${API_BASES.UDS}/schemas` is requested as `/api/data/schemas`, the path the old data host
 * served as `/api/schemas`.
 */
export const API_BASES = {
  /** Data Gateway and Storage (the old "UDS" and "BLOCKS_DATA" bases, both `/api` on the data host). */
  UDS: "",
  BLOCKS_DATA: "",
  /** os's Log controller (`/api/os/Log/*`), called with the os client. */
  LMT: "",
} as const;
