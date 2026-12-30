import { expect, type APIRequestContext, type Page } from "@playwright/test";
import type { ConsoleApi } from "./console-api";

/**
 * Helpers for the Data Gateway JSON import (story #362) API spec: Storage uploads of the import files and the
 * `data-import` notification capture. Uploads follow e2e/logic/support/storage-files.ts (presign → PUT to the
 * provider URL → complete-upload when the server asks for it), as Private files in the Data Gateway module folder
 * (ModuleName.DataGateway = 11, client constants/modules.constants.ts), the way the import dialog uploads. No URL,
 * header value or file content is ever printed.
 */

/** The `data-import` notification payload (spec #362 §6.4, property names exactly as sent). */
export type DataImportError = {
  Record: number | null;
  Field: string | null;
  Message: string;
  ValidationType: string | null;
};

export type DataImportPayload = {
  IsSuccess?: boolean;
  SchemaName?: string;
  FileId?: string;
  CorrelationId?: string;
  ImportedCount?: number;
  SkippedCount?: number;
  ErrorCode?: string | null;
  TotalErrorCount?: number;
  Errors?: DataImportError[];
  title?: string;
  description?: string;
};

export const DATA_IMPORT_BLOCKED =
  "BLOCKED: no data-import notification within 60 s — check the root notification-config:data-import row (DevOps prerequisite)";

/** ModuleName.DataGateway (client app/constants/modules.constants.ts). */
const DATA_GATEWAY_MODULE = 11;

/**
 * Records every `data-import` window event's payload (genesis-os dispatches one window event per notification
 * name), as schema-import-api.spec.ts records `schema-import`: `denormalizedPayload` parsed when it is a string,
 * and unwrapped when it sits inside `Message`. Must be installed before the console page loads; a navigation
 * clears what was recorded.
 */
export async function installDataImportCapture(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const w = window as unknown as { __e2eDataImport: unknown[] };
    w.__e2eDataImport = [];
    const parse = (value: unknown): unknown => {
      if (typeof value !== "string") return value;
      try {
        return JSON.parse(value);
      } catch {
        return null;
      }
    };
    window.addEventListener("data-import", (event) => {
      const detail = (event as CustomEvent).detail as {
        message?: { denormalizedPayload?: unknown };
      };
      let payload = parse(detail?.message?.denormalizedPayload) as Record<string, unknown> | null;
      if (payload && typeof payload === "object" && "Message" in payload) {
        const inner = parse(payload.Message);
        if (inner && typeof inner === "object") payload = inner as Record<string, unknown>;
      }
      w.__e2eDataImport.push(payload);
    });
  });
}

/** Every recorded `data-import` payload, optionally only those with `correlationId`. */
export async function dataImportPayloads(
  page: Page,
  correlationId?: string,
): Promise<DataImportPayload[]> {
  const all = await page.evaluate(
    () =>
      ((window as unknown as { __e2eDataImport?: unknown[] }).__e2eDataImport ??
        []) as DataImportPayload[],
  );
  return correlationId === undefined
    ? all
    : all.filter((payload) => payload?.CorrelationId === correlationId);
}

/** Waits for the one `data-import` payload of `correlationId`; fails with the BLOCKED message when none comes. */
export async function waitForDataImportPayload(
  page: Page,
  correlationId: string,
  timeout = 60_000,
): Promise<DataImportPayload> {
  await expect
    .poll(async () => (await dataImportPayloads(page, correlationId)).length, {
      timeout,
      intervals: [1_000, 2_000],
      message: DATA_IMPORT_BLOCKED,
    })
    .toBeGreaterThan(0);
  const payloads = await dataImportPayloads(page, correlationId);
  expect(payloads, `exactly one data-import payload for ${correlationId}`).toHaveLength(1);
  return payloads[0];
}

/**
 * Stores `content` as a Private JSON file in the Data Gateway module folder and returns its id once Storage
 * reads it as verified (complete-upload answers Verified, or get-file answers when no completion is required).
 */
export async function uploadImportFile(
  api: ConsoleApi,
  request: APIRequestContext,
  name: string,
  content: string,
): Promise<string> {
  const buffer = Buffer.from(content, "utf-8");
  const presign = await api.post("/api/data/files/get-pre-signed-url-for-upload", {
    name,
    projectKey: api.blocksKey,
    accessModifier: "Private",
    metaData: "",
    parentDirectoryId: "",
    tags: "",
    moduleName: DATA_GATEWAY_MODULE,
    sizeInBytes: buffer.length,
    contentType: "application/json",
  });
  expect(presign.ok(), `get-pre-signed-url-for-upload answered HTTP ${presign.status()}`).toBe(
    true,
  );
  const session = (await presign.json()) as {
    isSuccess?: boolean;
    errors?: unknown;
    fileId?: string;
    uploadUrl?: string;
    fileVersionId?: string;
    requiredHeaders?: Record<string, string> | null;
    uploadCompletionRequired?: boolean;
  };
  expect(
    Boolean(session.isSuccess && session.fileId && session.uploadUrl),
    `upload session for ${name} (errors: ${JSON.stringify(session.errors ?? null)})`,
  ).toBe(true);

  // The provider URL is pre-signed: no console cookie or tenant key goes with the bytes.
  const put = await request.put(session.uploadUrl!, {
    headers: { "Content-Type": "application/json", ...(session.requiredHeaders ?? {}) },
    data: buffer,
  });
  expect(put.ok(), `the storage provider answered HTTP ${put.status()} for ${name}`).toBe(true);

  const fileId = session.fileId!;
  if (session.uploadCompletionRequired && session.fileVersionId) {
    const done = await api.post("/api/data/files/complete-upload", {
      fileId,
      fileVersionId: session.fileVersionId,
    });
    const completion = (await done.json().catch(() => ({}))) as { verificationStatus?: string };
    expect(completion.verificationStatus, `complete-upload for ${name}`).toBe("Verified");
  } else {
    await expect
      .poll(async () => (await readStorageFile(api, fileId)).verified, {
        timeout: 60_000,
        intervals: [1_000, 2_000],
        message: `${name} readable in Storage`,
      })
      .toBe(true);
  }
  return fileId;
}

/** Storage's get-file view of `fileId`: whether it is listed, and whether its content is readable. */
export async function readStorageFile(
  api: ConsoleApi,
  fileId: string,
): Promise<{ listed: boolean; verified: boolean; name?: string }> {
  const info = await api.get(
    `/api/data/files/get-file?FileId=${encodeURIComponent(fileId)}&ProjectKey=${encodeURIComponent(api.blocksKey)}&ConfigurationName=`,
  );
  if (!info.ok()) return { listed: false, verified: false };
  const body = (await info.json().catch(() => ({}))) as {
    itemId?: string;
    name?: string;
    verificationStatus?: string | null;
  };
  const status = body.verificationStatus ?? null;
  return {
    listed: Boolean(body.name || body.itemId),
    verified: status === null || status === "Verified",
    name: body.name,
  };
}

/** Storage's delete-file call, as the Storage page's Delete action. */
export async function deleteStorageFile(api: ConsoleApi, fileId: string): Promise<void> {
  const deleted = await api.post("/api/data/files/delete-file", {
    fileId,
    projectKey: api.blocksKey,
  });
  expect(deleted.ok(), `delete-file answered HTTP ${deleted.status()}`).toBe(true);
}
