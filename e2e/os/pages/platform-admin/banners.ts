import { expect, type Locator, type Page, type Request } from "@playwright/test";

/** Headers the console sends to the os Api, captured from its own traffic so page-side calls reuse the session. */
export type ApiHeaders = Record<string, string>;

export type ApiResult<T> = { status: number; json: T; ms: number };

export type ActiveBanner = Record<string, unknown> & {
  id: string;
  version: number;
  type: string;
  message: string;
  isClosable: boolean;
  details?: { title?: string } | null;
};

export type BannerRow = {
  id: string;
  name: string;
  version: number;
  order: number;
  status: string;
};

export type BannerBody = Record<string, unknown> & {
  id: string;
  name: string;
  message: string;
  version: number;
};

const pickApiHeaders = (req: Request): ApiHeaders | null => {
  if (!/\/api\/os\//i.test(req.url())) return null;
  const all = req.headers();
  const out: ApiHeaders = { "content-type": "application/json" };
  for (const key of ["authorization", "x-blocks-key", "x-requested-with"]) {
    if (all[key]) out[key] = all[key];
  }
  return out.authorization || out["x-blocks-key"] ? out : null;
};

/** Runs `open`, and returns the headers of the first os Api call the console made meanwhile. */
export async function captureOsApiHeaders(
  page: Page,
  open: () => Promise<void>,
): Promise<ApiHeaders> {
  let headers: ApiHeaders | null = null;
  const onRequest = (req: Request) => {
    headers ??= pickApiHeaders(req);
  };
  page.on("request", onRequest);
  try {
    await open();
    await expect.poll(() => headers !== null, { timeout: 30_000 }).toBe(true);
  } finally {
    page.off("request", onRequest);
  }
  return headers!;
}

/** A same-origin call from inside the page (cookies travel with the console's session), with its duration. */
export async function pageApi<T>(
  page: Page,
  headers: ApiHeaders,
  method: "GET" | "POST" | "DELETE",
  path: string,
  body?: unknown,
): Promise<ApiResult<T>> {
  return page.evaluate(
    async ({ method, path, headers, body }) => {
      const started = performance.now();
      const res = await fetch(path, {
        method,
        credentials: "include",
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      const text = await res.text();
      const ms = performance.now() - started;
      let json: unknown = {};
      try {
        json = text ? JSON.parse(text) : {};
      } catch {
        json = { raw: text.slice(0, 200) };
      }
      return { status: res.status, json: json as T, ms };
    },
    { method, path, headers, body },
  );
}

export const p95 = (values: number[]) => {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.max(0, Math.ceil(sorted.length * 0.95) - 1)];
};

export const bannersApi = {
  active: (service?: string) =>
    `/api/os/PlatformBanners/GetActive${service === undefined ? "" : `?service=${encodeURIComponent(service)}`}`,
  list: "/api/os/PlatformAdminBanners/List",
  get: (id: string) => `/api/os/PlatformAdminBanners/Get?id=${encodeURIComponent(id)}`,
  save: "/api/os/PlatformAdminBanners/Save",
  remove: (id: string) => `/api/os/PlatformAdminBanners/Delete?id=${encodeURIComponent(id)}`,
  reorder: "/api/os/PlatformAdminBanners/Reorder",
};

/** The banner list page. */
export class BannersListPage {
  constructor(readonly page: Page) {}

  heading = () => this.page.getByRole("heading", { name: "Banners", exact: true });

  row(name: string): Locator {
    return this.page.getByRole("row").filter({ hasText: name });
  }

  /** A status filter: its accessible name is the label followed by the count, "Live now (2)". */
  filter(label: string): Locator {
    return this.page.getByRole("button", { name: `${label} (` });
  }

  async expectToast(text: string) {
    await expect(this.page.getByText(text, { exact: true }).first()).toBeVisible({
      timeout: 30_000,
    });
  }
}

/** The banner editor (new or existing). */
export class BannerEditorPage {
  constructor(readonly page: Page) {}

  field = (label: string) => this.page.getByLabel(label, { exact: true });
  radio = (name: string | RegExp) => this.page.getByRole("radio", { name });
  checkbox = (name: string) => this.page.getByRole("checkbox", { name, exact: true });
  switchFor = (name: string | RegExp) => this.page.getByRole("switch", { name });
  save = () => this.page.getByRole("button", { name: "Save", exact: true }).click();
  preview = () => this.page.getByRole("complementary", { name: "Preview" });
}
