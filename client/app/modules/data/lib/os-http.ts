import { api } from "@/lib/http-client";

/**
 * os's client (base `/api/os`) for the os endpoints the data console calls (`/api/Log/*`, `/api/Notification/Save`).
 * Kept apart from `./http` (the data client) so a service names which service it talks to, and a test can mock one
 * without the other.
 */
export const http = api.os;
