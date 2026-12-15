import { http } from "@/lib/http/http-client";
import { SERVICE_NAME } from "@/constants/service.constant";
import type { IPlatformBanner } from "@/components/platform-banner/platform-banner.types";

/** The live banners of one app, for any signed-in user. At most 3, in the admins' order. */
export const PLATFORM_BANNERS_ACTIVE_ENDPOINT = "/api/os/PlatformBanners/GetActive";

/** A call that has not answered by then is aborted; the next refresh tries again. */
export const GET_ACTIVE_TIMEOUT_MS = 5_000;

interface IGetActivePlatformBannersResponse {
  isSuccess: boolean;
  banners?: IPlatformBanner[] | null;
}

/**
 * A 200 answer that is not a success. It carries a status like the http client's errors, so error reporting treats
 * it as an answered request rather than a crash.
 */
export class PlatformBannersUnavailableError extends Error {
  readonly status = 200;

  constructor() {
    super("GetActive did not answer with banners.");
    this.name = "PlatformBannersUnavailableError";
  }
}

/**
 * The live Blocks OS banners. Aborted when `signal` aborts (the query was cancelled) or after
 * `GET_ACTIVE_TIMEOUT_MS`, whichever comes first.
 */
export async function getActivePlatformBanners(signal?: AbortSignal): Promise<IPlatformBanner[]> {
  const controller = new AbortController();
  const abort = () => controller.abort();
  if (signal?.aborted) abort();
  signal?.addEventListener("abort", abort, { once: true });
  const timer = setTimeout(abort, GET_ACTIVE_TIMEOUT_MS);
  try {
    const response = await http.get<IGetActivePlatformBannersResponse>(
      `${PLATFORM_BANNERS_ACTIVE_ENDPOINT}?service=${encodeURIComponent(SERVICE_NAME)}`,
      undefined,
      { signal: controller.signal },
    );
    if (!response?.isSuccess || !Array.isArray(response.banners)) {
      throw new PlatformBannersUnavailableError();
    }
    return response.banners;
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener("abort", abort);
  }
}
