import { test, expect } from "../../support/test-base";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import { deleteStorageFile, uploadStorageFile } from "../../support/storage-files";

/**
 * Storage file responses return the real parent directory id — blocks-os-net-react#229 §10 (story #227), on dev
 * after the merge.
 *
 * The calls reuse the signed-in console's own credentials (signedInConsoleApi) in the suite's shared project.
 * Two directories A and B are created under the DefaultCloud module directory, one small text file is uploaded
 * into A with the Upload dialog's calls (uploadStorageFile), then moved to B and copied back into A. get-file,
 * get-files and get-files-info must report the directory each time. Everything the test creates is deleted in
 * `finally`. No URL, token or key is printed.
 *
 * Not covered here (spec §10): root files (C3, C4), legacy documents (H7, C1, C2, C13) and the Logic routes (H8)
 * cannot be created or reached with this account; the Mongo integration and unit tests cover them.
 */

type FileBody = { itemId?: string; parentDirectoryID?: string | null; isSuccess?: boolean };

// ModuleName.DefaultCloud (client constants/modules.constants.ts), as the Storage page sends.
const DEFAULT_CLOUD = 3;

async function createDirectory(api: ConsoleApi, name: string): Promise<string> {
  const created = await api.post("/api/data/directory/create-directory", {
    name,
    moduleName: DEFAULT_CLOUD,
  });
  expect(created.status(), `create-directory ${name}`).toBe(201);
  const body = (await created.json()) as { directoryId?: string };
  expect(body.directoryId, `create-directory ${name} returns its id`).toBeTruthy();
  return body.directoryId!;
}

async function getFile(api: ConsoleApi, fileId: string): Promise<FileBody> {
  const response = await api.get(
    `/api/data/files/get-file?FileId=${encodeURIComponent(fileId)}&ProjectKey=${encodeURIComponent(api.blocksKey)}&ConfigurationName=`,
  );
  expect(response.status(), "get-file answers 200").toBe(200);
  return (await response.json()) as FileBody;
}

async function getFiles(api: ConsoleApi, fileIds: string[]): Promise<FileBody[]> {
  const response = await api.post("/api/data/files/get-files", { fileIds });
  expect(response.status(), "get-files answers 200").toBe(200);
  return (await response.json()) as FileBody[];
}

async function getFilesInfo(api: ConsoleApi, name: string): Promise<FileBody[]> {
  const response = await api.post("/api/data/files/get-files-info", {
    page: 0,
    pageSize: 10,
    filter: { name },
  });
  expect(response.status(), "get-files-info answers 200").toBe(200);
  const body = (await response.json()) as { data?: FileBody[]; totalCount?: number };
  return body.data ?? [];
}

/** The three Data read endpoints all report `directoryId` for `fileId`. */
async function expectParentEverywhere(
  api: ConsoleApi,
  fileId: string,
  fileName: string,
  directoryId: string,
  label: string,
): Promise<void> {
  expect((await getFile(api, fileId)).parentDirectoryID, `get-file ${label}`).toBe(directoryId);

  const files = await getFiles(api, [fileId]);
  expect(files, `get-files returns one item ${label}`).toHaveLength(1);
  expect(files[0].parentDirectoryID, `get-files ${label}`).toBe(directoryId);

  const info = await getFilesInfo(api, fileName);
  expect(info, `get-files-info finds exactly one ${fileName} ${label}`).toHaveLength(1);
  expect(info[0].parentDirectoryID, `get-files-info ${label}`).toBe(directoryId);
}

/** Cleanup must not hide the test's own failure; "not found" and similar answers are ignored. */
async function bestEffort(action: () => Promise<unknown>): Promise<void> {
  try {
    await action();
  } catch {
    // Already gone, or never created.
  }
}

test.describe("storage — file parent directory (blocks-os-net-react#229)", () => {
  test("§10 steps 1–9: get-file, get-files and get-files-info report the real directory after upload, move and copy", async ({
    page,
  }) => {
    const ts = Date.now();
    const fileName = `e2e-227-${ts}.txt`;
    let api: ConsoleApi | undefined;
    let dirA: string | undefined;
    let dirB: string | undefined;
    let fileId: string | undefined;
    let copyId: string | undefined;

    try {
      await test.step("Step 1: create directories A and B under the DefaultCloud module directory", async () => {
        api = await signedInConsoleApi(page);
        dirA = await createDirectory(api, `e2e-227-A-${ts}`);
        dirB = await createDirectory(api, `e2e-227-B-${ts}`);
      });

      await test.step("Step 2: upload a small text file into A", async () => {
        fileId = await uploadStorageFile(
          api!,
          page.request,
          { name: fileName, mimeType: "text/plain", buffer: Buffer.from(`e2e-227 ${ts}`) },
          { parentDirectoryId: dirA },
        );
      });

      await test.step("Step 3: get-file returns parentDirectoryID A (H1)", async () => {
        expect((await getFile(api!, fileId!)).parentDirectoryID).toBe(dirA);
      });

      await test.step("Step 4: get-files returns parentDirectoryID A (H2, single-file form)", async () => {
        const files = await getFiles(api!, [fileId!]);
        expect(files).toHaveLength(1);
        expect(files[0].parentDirectoryID).toBe(dirA);
      });

      await test.step("Step 5: get-files-info returns exactly one item with parentDirectoryID A (H3)", async () => {
        const info = await getFilesInfo(api!, fileName);
        expect(info).toHaveLength(1);
        expect(info[0].parentDirectoryID).toBe(dirA);
      });

      await test.step("Step 6: the DMS listing of A reports the same parent as get-file (H10)", async () => {
        const listing = await api!.get(
          `/api/data/objects/get-objects?ParentDirectoryId=${encodeURIComponent(dirA!)}&Type=file`,
        );
        expect(listing.status(), "get-objects answers 200").toBe(200);
        const body = (await listing.json()) as {
          items?: { itemId?: string; parentDirectoryId?: string | null }[];
        };
        const item = (body.items ?? []).find((entry) => entry.itemId === fileId);
        expect(item, "the uploaded file is listed in A").toBeTruthy();
        expect(item!.parentDirectoryId).toBe(dirA);
        expect((await getFile(api!, fileId!)).parentDirectoryID).toBe(item!.parentDirectoryId);
      });

      await test.step("Step 7: after a move to B, get-file, get-files and get-files-info return B (H4, H5)", async () => {
        const moved = await api!.post("/api/data/files/move-file", {
          fileId,
          targetDirectoryId: dirB,
        });
        expect(moved.status(), "move-file answers 200").toBe(200);
        await expectParentEverywhere(api!, fileId!, fileName, dirB!, "after the move");
      });

      await test.step("Step 8: a copy into A reports A; the source still reports B (H6)", async () => {
        const copied = await api!.post("/api/data/files/copy-file", {
          fileId,
          targetDirectoryId: dirA,
        });
        expect(copied.status(), "copy-file answers 200").toBe(200);
        copyId = ((await copied.json()) as { fileId?: string }).fileId;
        expect(copyId, "copy-file returns the copy's id").toBeTruthy();
        expect((await getFile(api!, copyId!)).parentDirectoryID, "the copy").toBe(dirA);
        expect((await getFile(api!, fileId!)).parentDirectoryID, "the source").toBe(dirB);
      });

      await test.step("Step 9: the get-file JSON has parentDirectoryID and no new property (C5)", async () => {
        const keys = Object.keys(await getFile(api!, fileId!));
        expect(keys.filter((key) => key === "parentDirectoryID")).toHaveLength(1);
        expect(keys).not.toContain("storedDirectoryId");
        expect(keys).not.toContain("directoryId");
      });

      await test.step("Negative: get-file with an empty FileId is still rejected as before (C7)", async () => {
        // C7 asks for exactly the error response dev gave before this change. FileId is a non-nullable string on
        // an [ApiController] action, so ASP.NET Core's model validation answers before the service runs: a 400
        // validation problem naming FileId (checked through the Api host's test pipeline; this change does not touch
        // that path). The service's own empty_file_id answer is covered by the unit tests.
        const empty = await api!.get(
          `/api/data/files/get-file?FileId=&ProjectKey=${encodeURIComponent(api!.blocksKey)}&ConfigurationName=`,
        );
        expect(empty.status()).toBe(400);
        const problem = (await empty.json()) as { errors?: Record<string, string[]> };
        expect(problem.errors?.FileId).toEqual(["The FileId field is required."]);
      });
    } finally {
      await test.step("[Cleanup] delete the copy, the file and directories A and B", async () => {
        if (!api) return;
        const consoleApi = api;
        for (const id of [copyId, fileId]) {
          if (id) await bestEffort(() => deleteStorageFile(consoleApi, id));
        }
        for (const [label, directoryId] of [
          ["A", dirA],
          ["B", dirB],
        ] as const) {
          if (!directoryId) continue;
          await bestEffort(async () => {
            const deleted = await consoleApi.post("/api/data/directory/delete-directory", {
              directoryId,
              permanent: true,
            });
            // A directory left behind does not fail the test, but it is reported (status only).
            if (!deleted.ok())
              test.info().annotations.push({
                type: "cleanup",
                description: `delete-directory ${label} answered HTTP ${deleted.status()}`,
              });
          });
        }
      });
    }
  });
});
