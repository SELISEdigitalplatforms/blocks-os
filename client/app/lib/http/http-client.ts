import { api } from "@/lib/http-client";

/** os calls go through `api.os` (`/api/os`). Kept so existing `import { http }` call sites resolve. */
export const http = api.os;
