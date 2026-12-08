import { randomUUID } from "node:crypto";
import { test, expect } from "../../support/test-base";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import { deleteStorageFile, uploadStorageFile } from "../../support/storage-files";

/**
 * get-files answers one entry per requested id — blocks-os-net-react#315 §10 (story #310), on dev after the merge.
 *
 * The calls reuse the signed-in console's own credentials (signedInConsoleApi) in the suite's shared project. Four
 * small text files are uploaded with the Upload dialog's calls (uploadStorageFile); one of them is deleted again so
 * that its id becomes a real stale reference, and a fresh random id stands for an id that never existed. Each
 * assertion names the spec criterion it proves. The files the test creates are deleted in `finally`. No URL, token
 * or key is printed.
 *
 * Not covered here (spec §10, proven by unit tests): forbidden files (C1, C2), provider failures and missing URLs
 * (H6, C6, C7), version-less records (C5), another project's id (C3), audit rows (H11) and the MailCraft rendering
 * (H12, covered by the client unit test; step 7 replays its request).
 */

type FileEntry = {
  itemId?: string | null;
  url?: string | null;
  isSuccess?: boolean;
  errors?: Record<string, string> | null;
};

const NOT_FOUND = { file: "not_found" };

async function postGetFiles(api: ConsoleApi, path: string, body: unknown): Promise<FileEntry[]> {
  const response = await api.post(path, body);
  expect(response.status(), `${path} answers 200 (H9)`).toBe(200);
  return (await response.json()) as FileEntry[];
}

function expectUrlEntry(entry: FileEntry, id: string, label: string): void {
  expect(entry.itemId, `${label}: itemId as sent (H10)`).toBe(id);
  expect(entry.isSuccess, `${label}: isSuccess`).toBe(true);
  expect(entry.url, `${label}: has a download URL`).toBeTruthy();
}

function expectErrorEntry(
  entry: FileEntry,
  id: string,
  errors: Record<string, string>,
  label: string,
): void {
  expect(entry.itemId, `${label}: itemId as sent (H10)`).toBe(id);
  expect(entry.isSuccess, `${label}: isSuccess`).toBe(false);
  expect(entry.errors, `${label}: errors`).toEqual(errors);
  // A boolean, so a regression never prints a signed URL into the report.
  expect(entry.url === null || entry.url === undefined, `${label}: no URL`).toBe(true);
}

/** The part of an entry that must match across routes (H7, H8): id, outcome and errors, not the signed URL. */
function outcomes(entries: FileEntry[]): unknown[] {
  return entries.map((entry) => [entry.itemId, entry.isSuccess, entry.errors ?? null]);
}

/** Cleanup must not hide the test's own failure; "not found" and similar answers are ignored. */
async function bestEffort(action: () => Promise<unknown>): Promise<void> {
  try {
    await action();
  } catch {
    // Already gone, or never created.
  }
}

test.describe("storage — get-files per-id outcomes (blocks-os-net-react#315)", () => {
  test("§10 steps 1–8: valid ids get URLs, stale, unknown and blank ids get their own not_found entry", async ({
    page,
  }) => {
    const ts = Date.now();
    const unknown = randomUUID();
    let api: ConsoleApi | undefined;
    const ids: { a?: string; b?: string; c?: string; gone?: string } = {};
    let mixedBatch: FileEntry[] = [];

    try {
      await test.step("Step 1: upload files a, b, c and gone, then delete gone", async () => {
        api = await signedInConsoleApi(page);
        for (const key of ["a", "b", "c", "gone"] as const) {
          ids[key] = await uploadStorageFile(api, page.request, {
            name: `e2e-310-${ts}-${key}.txt`,
            mimeType: "text/plain",
            buffer: Buffer.from(`e2e-310 ${ts} ${key}`),
          });
        }
        await deleteStorageFile(api, ids.gone!);
      });

      const { a, b, c, gone } = ids as Required<typeof ids>;

      await test.step("Step 2: a mixed batch gets 4 entries in request order (H1, H9, H10)", async () => {
        mixedBatch = await postGetFiles(api!, "/api/data/files/get-files", {
          fileIds: [a, b, gone, c],
        });
        expect(
          mixedBatch.map((entry) => entry.itemId),
          "request order (H1)",
        ).toEqual([a, b, gone, c]);
        expectUrlEntry(mixedBatch[0], a, "a");
        expectUrlEntry(mixedBatch[1], b, "b");
        expectErrorEntry(mixedBatch[2], gone, NOT_FOUND, "gone (H1)");
        expectUrlEntry(mixedBatch[3], c, "c");
      });

      await test.step("Step 3: duplicates, a blank and an unknown id (H4, C3, C4)", async () => {
        const entries = await postGetFiles(api!, "/api/data/files/get-files", {
          fileIds: [a, "  ", a, unknown, b],
        });
        expect(
          entries.map((entry) => entry.itemId),
          "one entry per distinct id at its first position (H4)",
        ).toEqual([a, "  ", unknown, b]);
        expectUrlEntry(entries[0], a, "a");
        expectErrorEntry(entries[1], "  ", NOT_FOUND, "blank id (C4)");
        expectErrorEntry(entries[2], unknown, NOT_FOUND, "unknown id (C3)");
        expectUrlEntry(entries[3], b, "b");
      });

      await test.step("Step 4: only invalid ids still answer 200, one entry each (C10)", async () => {
        const entries = await postGetFiles(api!, "/api/data/files/get-files", {
          fileIds: [gone, unknown],
        });
        expect(entries.length, "one entry per id (C10)").toBe(2);
        expectErrorEntry(entries[0], gone, NOT_FOUND, "gone (C10)");
        expectErrorEntry(entries[1], unknown, NOT_FOUND, "unknown (C10)");
      });

      await test.step("Step 5: request-level errors (C8, C9)", async () => {
        const empty = await postGetFiles(api!, "/api/data/files/get-files", { fileIds: [] });
        expect(empty.length, "an empty list gets one empty_file_id entry (C8)").toBe(1);
        expect(empty[0].errors).toEqual({ empty_file_id: "file_id_should_not_be_empty" });

        for (const path of ["/api/data/files/get-files", "/api/logic/Storage/GetFiles"]) {
          const missing = await api!.post(path, {});
          expect(missing.status(), `${path} without fileIds keeps today's 400 (C8, D7)`).toBe(400);
        }

        const unknownConfiguration = await postGetFiles(api!, "/api/data/files/get-files", {
          fileIds: [a],
          configurationName: `e2e-310-missing-${ts}`,
        });
        expect(unknownConfiguration.length, "an unknown configuration gets one entry (C9)").toBe(1);
        expect(unknownConfiguration[0].errors).toEqual({
          configuration: "configuration_not_found",
        });
        expect(
          unknownConfiguration[0].itemId ?? null,
          "request-level errors carry no itemId",
        ).toBeNull();
      });

      await test.step("Step 6: the GetFiles alias answers like get-files (H8)", async () => {
        const alias = await postGetFiles(api!, "/api/data/files/GetFiles", {
          fileIds: [a, b, gone, c],
        });
        expect(outcomes(alias)).toEqual(outcomes(mixedBatch));
      });

      await test.step("Step 7: the Logic route with MailCraft's body (H7, H12)", async () => {
        const entries = await postGetFiles(api!, "/api/logic/Storage/GetFiles", {
          fileIds: [a, gone, c],
          configurationName: "Default",
        });
        expect(entries.length, "one entry per id (H7)").toBe(3);
        expectUrlEntry(entries[0], a, "a");
        expectErrorEntry(entries[1], gone, NOT_FOUND, "gone (H12)");
        expectUrlEntry(entries[2], c, "c");
      });
    } finally {
      await test.step("[Cleanup] delete files a, b and c (and gone if its delete failed)", async () => {
        if (!api) return;
        const consoleApi = api;
        for (const id of [ids.a, ids.b, ids.c, ids.gone]) {
          if (id) await bestEffort(() => deleteStorageFile(consoleApi, id));
        }
      });
    }
  });
});
