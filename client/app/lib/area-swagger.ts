import { getRuntimeEnv } from "@/lib/runtime-env";

/** The five areas this app's Api serves (server `Areas`), each with its own Swagger document. */
export const API_AREAS = ["os", "data", "logic", "localization", "monitor"] as const;

export type ApiArea = (typeof API_AREAS)[number];

export const isApiArea = (value: string): value is ApiArea =>
  (API_AREAS as readonly string[]).includes(value);

/**
 * The Api's Swagger UI opened on one area's document. One Api serves all five areas from the
 * console's own origin (one Swagger UI, one document per area named after the area), so the link
 * never points at the old per-service hosts (`BLOCKS_DATA_BASE_URL` and the others).
 */
export const getAreaSwaggerUrl = (area: ApiArea): string => {
  const origin = getRuntimeEnv("BLOCKS_OS_BASE_URL").replace(/\/+$/, "");
  return `${origin}/swagger/index.html?urls.primaryName=${area}`;
};
