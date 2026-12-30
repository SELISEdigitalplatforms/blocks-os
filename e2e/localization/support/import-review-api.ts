import { expect, type APIResponse, type Page, type Request, type Route } from "@playwright/test";
import type { BulkKeyApi } from "./bulk-key-api";

/**
 * The background import review (blocks-os-net-react#305, story #298 Phase 2, spec §6.3): the review
 * endpoints called with the session the console itself uses, the file step's expected size limit, and a
 * gate that keeps the dialog on "Analysing file…" while a step looks at it.
 */

export type ImportReviewStatus = "analysing" | "ready" | "failed";

export interface ImportReviewBody {
  isSuccess?: boolean;
  reviewId?: string;
  status?: ImportReviewStatus;
  fileId?: string;
  fileName?: string;
  errorCode?: string | null;
  problems?: { row: number | null; message: string }[] | null;
  errors?: Record<string, unknown> | null;
}

export interface ImportReviewAnswer {
  status: number;
  body: ImportReviewBody;
}

const isRequest = (request: Request, action: string) =>
  request.method() === "POST" && new URL(request.url()).pathname.endsWith(`/Key/${action}`);

/** `POST Key/UilmImportPreview` from the console. */
export const isPreviewRequest = (request: Request) => isRequest(request, "UilmImportPreview");

/** `POST Key/UilmImportReview` (the status of one review) from the console. */
export const isReviewStatusRequest = (request: Request) => isRequest(request, "UilmImportReview");

/** The Storage upload sequence's first call: one per uploaded file (today's `isPresign`). */
export const isPresignRequest = (request: Request) =>
  request.url().includes("/Storage/GetPreSignedUrlForUpload") && request.method() === "POST";

const REVIEW_STATUS_URL = /\/Key\/UilmImportReview(?:[?#]|$)/;

/** The review endpoints of the localization service, with the console's own headers. */
export class ImportReviewApi {
  constructor(private readonly api: BulkKeyApi) {}

  private async post(action: string, data: unknown): Promise<ImportReviewAnswer> {
    const response: APIResponse = await this.api.page.request.post(
      `${this.api.base}/Key/${action}`,
      { headers: this.api.headers, data },
    );
    const text = await response.text();
    let body: ImportReviewBody = {};
    try {
      body = text ? (JSON.parse(text) as ImportReviewBody) : {};
    } catch {
      body = {};
    }
    return { status: response.status(), body };
  }

  /** Starts a review of an uploaded file; answers `analysing` at once (H1). */
  preview(fileId: string) {
    return this.post("UilmImportPreview", { fileId });
  }

  /** Starts a review with any body: an `.xlf` also takes `xlfLanguage` and a module (#416 §6.1). */
  previewWith(data: Record<string, unknown>) {
    return this.post("UilmImportPreview", data);
  }

  /** The direct import of the CLI and the browser extension (no review); refused for an `.xlf` (#416 C9). */
  directImport(fileId: string) {
    return this.post("UilmImport", { fileId, messageCoRelationId: crypto.randomUUID() });
  }

  /** The status of one of the caller's reviews; 404 REVIEW_NOT_FOUND when it is gone. */
  review(reviewId: string) {
    return this.post("UilmImportReview", { reviewId });
  }

  /** The caller's newest open review; 404 REVIEW_NOT_FOUND when there is none. */
  openReview() {
    return this.post("UilmImportOpenReview", {});
  }

  cancel(reviewId: string) {
    return this.post("UilmImportCancelReview", { reviewId });
  }

  /** Expects the review to be gone: 404 with REVIEW_NOT_FOUND. */
  async expectGone(reviewId: string, what: string) {
    const answer = await this.review(reviewId);
    expect(answer.status, `${what}: UilmImportReview answers 404`).toBe(404);
    expect(JSON.stringify(answer.body), `${what}: REVIEW_NOT_FOUND`).toContain("REVIEW_NOT_FOUND");
  }

  /** Waits until the worker has ended the review (`ready` or `failed`) and returns it. */
  async waitUntilAnalysed(reviewId: string, timeout = 120_000): Promise<ImportReviewBody> {
    let last: ImportReviewAnswer | undefined;
    await expect
      .poll(
        async () => {
          last = await this.review(reviewId);
          return last.status === 200 ? last.body.status : `HTTP ${last.status}`;
        },
        { timeout, intervals: [2_000] },
      )
      .toMatch(/^(ready|failed)$/);
    return last!.body;
  }

  /**
   * Ends every open review of the account: reopening Import keys shows the newest open review (D17), so a
   * step or a later spec that expects the empty file step needs none. Never throws.
   */
  async cancelOpenReviews() {
    for (let round = 0; round < 5; round += 1) {
      try {
        const open = await this.openReview();
        if (open.status !== 200 || !open.body.reviewId) return;
        const cancelled = await this.cancel(open.body.reviewId);
        if (cancelled.status !== 200 && cancelled.status !== 404) return;
      } catch {
        return;
      }
    }
  }
}

/**
 * Holds the console's `UilmImportReview` status requests, so the dialog stays on "Analysing file…" until
 * `release` (the worker may already be done). Only the page's requests are held, not `page.request`.
 */
export async function holdReviewStatus(page: Page) {
  let open!: () => void;
  const gate = new Promise<void>((resolve) => {
    open = resolve;
  });
  const handler = async (route: Route) => {
    await gate;
    await route.continue().catch(() => undefined);
  };
  await page.route(REVIEW_STATUS_URL, handler);
  let released = false;
  return {
    async release() {
      if (released) return;
      released = true;
      open();
      await page.unroute(REVIEW_STATUS_URL, handler).catch(() => undefined);
    },
  };
}

/** Bytes in one MB, as the import limits count them. */
export const BYTES_PER_MB = 1024 * 1024;

/** The import's own file limit (`UilmImportLimits.MaxFileBytes`, spec §6.1). */
export const IMPORT_MAX_FILE_BYTES = 49 * BYTES_PER_MB;

/** Storage's limit for a configuration without one, and the most any configuration takes. */
const STORAGE_DEFAULT_BYTES = 5 * BYTES_PER_MB;
const STORAGE_CEILING_BYTES = 100 * BYTES_PER_MB;

/** The configuration the import uploads to. */
const IMPORT_STORAGE_CONFIGURATION = "Default";

const STORAGE_GETS_URL = /\/Storage\/Gets(?:[?#]|$)/i;
const DROPPED_HEADERS = /^(cookie|host|content-length|accept-encoding|connection|sec-.*|:.*)$/i;

export interface ImportFileLimit {
  /** The limit the file step shows: min(storage limit, 49 MB). */
  maxBytes: number;
  /** The Default configuration's limit, or null when the configurations cannot be read. */
  storageBytes: number | null;
  /** The text the file step shows, "JSON, CSV, XLSX · one file · max {n} MB". */
  limitLine: string;
}

/** A limit in whole MB as the console writes it (rounded down; one decimal below 1 MB). */
export const toLimitMb = (bytes: number) =>
  bytes >= BYTES_PER_MB
    ? Math.floor(bytes / BYTES_PER_MB)
    : Math.floor((bytes / BYTES_PER_MB) * 10) / 10;

/** The expected file step limit from the configurations Storage answers (spec §6.9, H10). */
export function expectedImportFileLimit(
  configurations: { name?: string; maxFileSizeInBytes?: number | null }[] | null,
): ImportFileLimit {
  const configuration = configurations?.find((item) => item?.name === IMPORT_STORAGE_CONFIGURATION);
  let storageBytes: number | null = null;
  if (configuration) {
    const own = configuration.maxFileSizeInBytes ?? 0;
    storageBytes = Math.min(own > 0 ? own : STORAGE_DEFAULT_BYTES, STORAGE_CEILING_BYTES);
  }
  const maxBytes = Math.min(storageBytes ?? IMPORT_MAX_FILE_BYTES, IMPORT_MAX_FILE_BYTES);
  return {
    maxBytes,
    storageBytes,
    limitLine: `JSON, CSV, XLSX · one file · max ${toLimitMb(maxBytes)} MB`,
  };
}

/**
 * Opens the Import keys dialog with `open` and reads the project's storage configurations again with
 * the headers of the console's own `Storage/Gets` call (the call the file step makes for its limit).
 * Configurations that cannot be read give the import limit (49 MB), as the console shows then.
 */
export async function readImportFileLimit(
  page: Page,
  open: () => Promise<void>,
): Promise<ImportFileLimit> {
  let gets: Request | undefined;
  const onRequest = (request: Request) => {
    if (request.method() === "GET" && STORAGE_GETS_URL.test(request.url())) gets = request;
  };
  page.on("request", onRequest);
  try {
    await open();
    await expect
      .poll(() => gets !== undefined, { timeout: 15_000 })
      .toBe(true)
      .catch(() => undefined);
  } finally {
    page.off("request", onRequest);
  }
  if (!gets) return expectedImportFileLimit(null);
  const headers: Record<string, string> = {};
  for (const [key, value] of Object.entries(await gets.allHeaders())) {
    if (!DROPPED_HEADERS.test(key)) headers[key] = value;
  }
  const response = await page.request.get(gets.url(), { headers });
  if (!response.ok()) return expectedImportFileLimit(null);
  const body: unknown = await response.json().catch(() => null);
  return expectedImportFileLimit(
    Array.isArray(body) ? (body as { name?: string; maxFileSizeInBytes?: number }[]) : null,
  );
}
