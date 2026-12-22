import type { Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { LocalizationApi, type ApiExportRecord } from "../../support/pages/translations.page";

// SPEC23 §10: the key export API against the deployed API and worker. The suite creates its own module
// and keys, exports them, and removes the module afterwards. Export records and files are kept (retention:
// keep forever); every record is named in the log by its file id. The re-import round trip (H9) needs
// SPEC20's import preview and is covered by the server round-trip tests until SPEC20 is deployed.

const MODULE = `e2e-export-${Date.now().toString(36)}`;
const FILE_NAME = (format: string, ext: string) => new RegExp(`^uilm_${format}_\\d{14}\\.${ext}$`);
const BOM = [0xef, 0xbb, 0xbf];

type ExportResponse = {
  isSuccess: boolean;
  fileId?: string;
  fileName?: string;
  errors?: Record<string, string>;
};

/** The project's tenant id, as the console keeps it for Storage calls (useProjectStore.selectedProject). */
async function projectTenantId(page: Page): Promise<string> {
  const tenantId = await page.evaluate(() => {
    for (let i = 0; i < localStorage.length; i++) {
      const raw = localStorage.getItem(localStorage.key(i) ?? "") ?? "";
      if (!raw.includes("selectedProject")) continue;
      try {
        const parsed = JSON.parse(raw) as { state?: { selectedProject?: { tenantId?: string } } };
        const id = parsed.state?.selectedProject?.tenantId;
        if (id) return id;
      } catch {
        // not JSON; try the next entry
      }
    }
    return "";
  });
  expect(tenantId, "the console has a selected project").not.toBe("");
  return tenantId;
}

async function startExport(
  api: LocalizationApi,
  body: Record<string, unknown>,
): Promise<ExportResponse> {
  const response = await api.uilmExport({ messageCoRelationId: crypto.randomUUID(), ...body });
  expect(response.status(), await response.text()).toBe(200);
  const result = (await response.json()) as ExportResponse;
  expect(result.isSuccess).toBe(true);
  expect(result.fileId).toBeTruthy();
  console.log(`[e2e] export queued: ${result.fileId} ${result.fileName}`);
  return result;
}

async function download(page: Page, api: LocalizationApi, fileId: string): Promise<Buffer> {
  const url = await api.exportDownloadUrl(fileId, await projectTenantId(page));
  const response = await page.request.get(url);
  expect(response.status()).toBe(200);
  return response.body();
}

test.describe("Key export API (SPEC23)", () => {
  test.describe.configure({ mode: "serial" });

  let api: LocalizationApi;
  let moduleId = "";
  let defaultLanguage = "";
  let otherLanguage = "";

  test.beforeAll(async ({ browser }) => {
    const page = await browser.newPage();
    api = await LocalizationApi.capture(page);
    const languages = await api.languages();
    defaultLanguage = languages.find((l) => l.isDefault)?.languageCode ?? "";
    otherLanguage = languages.find((l) => !l.isDefault)?.languageCode ?? "";
    test.skip(
      !defaultLanguage || !otherLanguage,
      "The project needs a default and one other language.",
    );
    moduleId = await api.createModule(MODULE);
    await api.saveKeys([
      { keyName: "A_KEY", moduleId, culture: defaultLanguage, value: "Alpha" },
      { keyName: "B_KEY", moduleId, culture: defaultLanguage, value: "Beta" },
    ]);
  });

  test.afterAll(async () => {
    if (moduleId) await api.deleteModule(moduleId);
  });

  test("H1-H4: JSON export of a normalised language is Ready and holds only that language", async ({
    page,
  }) => {
    await LocalizationApi.capture(page);
    const started = await startExport(api, {
      outputType: 0,
      appIds: [moduleId],
      languages: [otherLanguage.toUpperCase(), "it-XX"],
    });
    expect(started.fileName).toMatch(FILE_NAME("json", "json"));

    const record = await api.waitForUilmExport(started.fileId!);
    expect(record.status, record.errorMessage ?? "").toBe("Ready");
    expect(record.languages).toEqual([otherLanguage]);
    expect(record.ignoredLanguages).toEqual(["it-XX"]);
    expect(record.keyCount).toBe(2);

    const keys = JSON.parse((await download(page, api, started.fileId!)).toString("utf8")) as {
      KeyName: string;
      Resources: { Culture: string }[];
    }[];
    expect(keys.map((k) => k.KeyName)).toEqual(["A_KEY", "B_KEY"]);
    for (const key of keys) {
      for (const resource of key.Resources) expect(resource.Culture).toBe(otherLanguage);
    }
  });

  test("H5, H6, H8: CSV starts with a BOM, is sorted and repeatable, and downloads through a signed URL", async ({
    page,
  }) => {
    await LocalizationApi.capture(page);
    const files: Buffer[] = [];
    for (let run = 0; run < 2; run++) {
      const started = await startExport(api, { outputType: 4, appIds: [moduleId], languages: [] });
      expect(started.fileName).toMatch(FILE_NAME("csv", "csv"));
      expect((await api.waitForUilmExport(started.fileId!)).status).toBe("Ready");
      if (run === 0) {
        const url = await api.exportDownloadUrl(started.fileId!, await projectTenantId(page));
        // Private files come with a signature and an expiry (Azure: sig= and se=).
        expect(url).toMatch(/[?&](sig|X-Amz-Signature|Signature)=/i);
      }
      files.push(await download(page, api, started.fileId!));
    }

    expect([...files[0].subarray(0, 3)]).toEqual(BOM);
    const lines = files[0].subarray(3).toString("utf8").split(/\r?\n/).filter(Boolean);
    expect(lines[0].startsWith("ItemId,ModuleId,Module,KeyName,")).toBe(true);
    expect(lines.slice(1).map((l) => l.split(",")[3])).toEqual(["A_KEY", "B_KEY"]);
    expect(files[1].equals(files[0])).toBe(true);
  });

  test("C1-C3: invalid requests are refused with their code and leave no record", async ({
    page,
  }) => {
    await LocalizationApi.capture(page);
    const before = (
      (await (
        await api.listUilmExports({ statuses: ["InProgress", "Ready", "Failed"] })
      ).json()) as { totalCount: number }
    ).totalCount;

    const cases: [Record<string, unknown>, string, string][] = [
      [{ outputType: 1 }, "OutputType", "UNSUPPORTED_OUTPUT_TYPE"],
      [
        { outputType: 3, startDate: "2026-12-02T00:00:00Z", endDate: "2026-12-01T00:00:00Z" },
        "EndDate",
        "INVALID_DATE_RANGE",
      ],
      [{ outputType: 0, languages: ["xx-XX"] }, "Languages", "NO_KNOWN_LANGUAGES"],
    ];
    for (const [body, field, code] of cases) {
      const response = await api.uilmExport(body);
      expect(response.status()).toBe(400);
      expect(((await response.json()) as ExportResponse).errors?.[field]).toBe(code);
    }

    const after = (
      (await (
        await api.listUilmExports({ statuses: ["InProgress", "Ready", "Failed"] })
      ).json()) as { totalCount: number }
    ).totalCount;
    expect(after).toBe(before);
  });

  test("C6, H10-H12: a failed XLF export is recorded and only listed when asked for", async ({
    page,
  }) => {
    await LocalizationApi.capture(page);
    // #416 (A8): XLF of the default language alone is a valid export now, so a missing reference file
    // makes the failed export instead of NO_TARGET_LANGUAGES.
    const started = await startExport(api, {
      outputType: 5,
      appIds: [moduleId],
      languages: [defaultLanguage],
      referenceFileId: crypto.randomUUID(),
    });
    const failed = await api.waitForUilmExport(started.fileId!);
    expect(failed.status).toBe("Failed");
    expect(failed.errorCode).toBe("REFERENCE_FILE_NOT_FOUND");
    expect(failed.errorMessage).toBe("The XLF reference file could not be read.");

    const ids = async (statuses?: string[]) =>
      (
        (await (await api.listUilmExports({ statuses, pageSize: 100 })).json()) as {
          uilmExportedFiles: ApiExportRecord[];
        }
      ).uilmExportedFiles.map((f) => f.fileId);
    expect(await ids()).not.toContain(started.fileId);
    expect(await ids(["InProgress", "Ready", "Failed"])).toContain(started.fileId);
    for (const row of (
      (await (await api.listUilmExports()).json()) as { uilmExportedFiles: ApiExportRecord[] }
    ).uilmExportedFiles) {
      expect(row.status).toBe("Ready");
    }

    const unknown = await api.getUilmExport(crypto.randomUUID());
    expect(unknown.status()).toBe(404);
    const blank = await api.getUilmExport(" ");
    expect(blank.status()).toBe(400);
  });

  test("C16: the CLI and extension request shapes are accepted and the extension's listing finds the file", async ({
    page,
  }) => {
    await LocalizationApi.capture(page);
    const start = new Date(Date.now() - 60_000).toISOString();
    // The CLI: camelCase, numeric outputType. The extension: extra projectKey and a random referenceFileId.
    const cli = await startExport(api, {
      outputType: 3,
      appIds: [moduleId],
      languages: [],
      callerTenantId: "cli",
    });
    const extension = await startExport(api, {
      outputType: 0,
      appIds: [moduleId],
      languages: [],
      projectKey: "ignored",
      referenceFileId: crypto.randomUUID(),
    });
    await api.waitForUilmExport(cli.fileId!);
    await api.waitForUilmExport(extension.fileId!);

    const listing = (await (await api.listUilmExports({ createdFrom: start })).json()) as {
      uilmExportedFiles: ApiExportRecord[];
    };
    const names = listing.uilmExportedFiles.map((f) => f.fileName);
    expect(names).toContain(extension.fileName);
    expect(names.every((name) => name.startsWith("uilm_"))).toBe(true);
  });
});
