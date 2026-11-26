import { getRuntimeEnv } from "@/lib/runtime-env";

/** The five areas this app's Api serves (server `Areas`), each with its own Swagger document. */
export const API_AREAS = ["os", "data", "logic", "localization", "monitor"] as const;

export type ApiArea = (typeof API_AREAS)[number];

export const isApiArea = (value: string): value is ApiArea =>
  (API_AREAS as readonly string[]).includes(value);

/**
 * The Api's Swagger UI opened on one area's document. One Api serves all five areas (one Swagger
 * UI, one document per area named after the area), so the link never points at the old
 * per-service hosts (`BLOCKS_DATA_BASE_URL` and the others).
 *
 * The link goes through the public gateway (`BLOCKS_PUBLIC_API_BASE_URL`, e.g.
 * `https://dev-api.blocksdevelopers.com/<area>/v4/swagger/index.html`), the URL callers use. Where
 * that is not configured (local dev), it falls back to the console's own origin, which serves the
 * same Swagger UI at `/swagger/index.html`.
 */
export const getAreaSwaggerUrl = (area: ApiArea): string => {
  const query = `swagger/index.html?urls.primaryName=${area}`;
  // getRuntimeEnv returns "" for an unset or unreplaced (__BLOCKS_..__) value.
  const publicApi = (getRuntimeEnv("BLOCKS_PUBLIC_API_BASE_URL") ?? "").trim().replace(/\/+$/, "");
  if (publicApi) {
    return `${publicApi}/${area}/v4/${query}`;
  }
  const origin = getRuntimeEnv("BLOCKS_OS_BASE_URL").replace(/\/+$/, "");
  return `${origin}/${query}`;
};
