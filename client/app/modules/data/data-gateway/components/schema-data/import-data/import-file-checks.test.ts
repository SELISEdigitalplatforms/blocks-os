import { describe, expect, it } from "vitest";
import {
  checkImportFile as checkFile,
  IMPORT_MAX_FILE_BYTES,
  STORAGE_DEFAULT_MAX_BYTES,
  STORAGE_MAX_BYTES_CEILING,
  storageLimitOf,
} from "@/modules/data/data-gateway/components/schema-data/import-data/import-file-checks";

/** A file whose reported size is `size` (the content is only read when the size checks pass). */
const fileOf = (text: string, name = "data.json", size?: number): File => {
  const file = new File([text], name, { type: "application/json" });
  if (size !== undefined) Object.defineProperty(file, "size", { value: size });
  return file;
};
const records = (count: number) =>
  JSON.stringify(Array.from({ length: count }, (_, i) => ({ Name: `N${i}` })));

const checkImportFile = (file: File | null, storageLimit: number | null) =>
  checkFile(file, storageLimit, "Order");
const exportOf = (extra: Record<string, unknown> = {}) =>
  fileOf(
    JSON.stringify({
      format: "blocks.data.schema-data-export",
      formatVersion: 1,
      schemaName: "Order",
      exportedAt: "2026-12-10T08:15:00.000Z",
      count: 1,
      piiFieldsOmitted: [],
      records: [{ ItemId: "a1", total: 1, CreatedDate: "2026-12-01T00:00:00.000Z" }],
      ...extra,
    }),
  );

describe("checkImportFile (§6.2)", () => {
  it("accepts a JSON array of 1 to 1000 records, with or without a byte order mark", async () => {
    expect(await checkImportFile(fileOf(records(1)), STORAGE_DEFAULT_MAX_BYTES)).toEqual({
      ok: true,
    });
    expect(await checkImportFile(fileOf(`\uFEFF${records(1000)}`, "DATA.JSON"), null)).toEqual({
      ok: true,
    });
  });

  it.each([
    ["no file", null, "CHECK_ONE_JSON_FILE"],
    ["a file without a .json name", fileOf("[]", "data.csv"), "CHECK_ONE_JSON_FILE"],
    ["broken JSON", fileOf('[{"Name":'), "CHECK_INVALID_JSON"],
    ["an object", fileOf('{"Name":"A"}'), "CHECK_NOT_AN_ARRAY"],
    ["an empty array", fileOf("[]"), "CHECK_NO_RECORDS"],
  ])("refuses %s", async (_, file, key) => {
    expect(await checkImportFile(file, STORAGE_DEFAULT_MAX_BYTES)).toEqual({
      ok: false,
      key,
      values: undefined,
    });
  });

  it("accepts a data export of the same schema", async () => {
    expect(await checkImportFile(exportOf(), null)).toEqual({ ok: true });
  });

  it.each([
    ["of another schema", { schemaName: "Product" }, "CHECK_EXPORT_SCHEMA"],
    ["of an unknown version", { formatVersion: 2 }, "CHECK_EXPORT_VERSION"],
    ["without records", { records: undefined }, "CHECK_NOT_AN_ARRAY"],
    ["with no records in it", { records: [] }, "CHECK_NO_RECORDS"],
    [
      "with more than 1000 records",
      { records: Array.from({ length: 1001 }, () => ({})) },
      "CHECK_TOO_MANY_RECORDS",
    ],
    ["with another format name", { format: "something-else" }, "CHECK_NOT_AN_ARRAY"],
  ])("refuses an export %s", async (_, extra, key) => {
    expect(await checkImportFile(exportOf(extra), null)).toMatchObject({ ok: false, key });
  });

  it("refuses more than 1000 records with the count", async () => {
    expect(await checkImportFile(fileOf(records(1001)), null)).toEqual({
      ok: false,
      key: "CHECK_TOO_MANY_RECORDS",
      values: { count: 1001, max: 1000 },
    });
  });

  it("puts the 10 MB import limit at 10,485,760 bytes, before the storage limit (T2)", async () => {
    const big = Number.MAX_SAFE_INTEGER;
    expect(await checkImportFile(fileOf(records(1), "a.json", IMPORT_MAX_FILE_BYTES), big)).toEqual(
      { ok: true },
    );
    expect(
      await checkImportFile(fileOf(records(1), "a.json", IMPORT_MAX_FILE_BYTES + 1), big),
    ).toMatchObject({
      key: "FILE_TOO_LARGE",
    });
    expect(
      await checkImportFile(
        fileOf(records(1), "a.json", 12 * 1024 * 1024),
        STORAGE_DEFAULT_MAX_BYTES,
      ),
    ).toMatchObject({
      key: "FILE_TOO_LARGE",
    });
  });

  it("refuses a file over the storage limit, and skips that check when the limit is unknown (C3, C13)", async () => {
    const sixMb = fileOf(records(1), "a.json", 6_291_456);
    expect(await checkImportFile(sixMb, STORAGE_DEFAULT_MAX_BYTES)).toMatchObject({
      ok: false,
      key: "STORAGE_LIMIT",
    });
    expect(await checkImportFile(sixMb, null)).toEqual({ ok: true });
    expect(await checkImportFile(sixMb, IMPORT_MAX_FILE_BYTES)).toEqual({ ok: true });
  });

  it("checks the size before reading the content", async () => {
    const file = fileOf("not json", "a.json", IMPORT_MAX_FILE_BYTES + 1);
    expect(await checkImportFile(file, null)).toMatchObject({ key: "FILE_TOO_LARGE" });
  });
});

describe("storageLimitOf (T3)", () => {
  it("reads maxFileSizeInBytes of the configuration named Default, trimmed and in any case", () => {
    expect(
      storageLimitOf([
        { name: "Other", maxFileSizeInBytes: 1 },
        { name: "  dEfAuLt ", maxFileSizeInBytes: IMPORT_MAX_FILE_BYTES },
      ]),
    ).toBe(IMPORT_MAX_FILE_BYTES);
  });

  it.each([
    ["no Default configuration", [{ name: "Other", maxFileSizeInBytes: 1 }]],
    ["no limit", [{ name: "Default" }]],
    ["a zero limit", [{ name: "Default", maxFileSizeInBytes: 0 }]],
    ["a negative limit", [{ name: "Default", maxFileSizeInBytes: -5 }]],
    ["no name", [{ name: null, maxFileSizeInBytes: 1 }]],
  ])("falls back to 5 MiB with %s", (_, configurations) => {
    expect(storageLimitOf(configurations)).toBe(STORAGE_DEFAULT_MAX_BYTES);
  });

  it("caps the limit at the 100 MiB platform ceiling", () => {
    expect(
      storageLimitOf([{ name: "Default", maxFileSizeInBytes: STORAGE_MAX_BYTES_CEILING + 1 }]),
    ).toBe(STORAGE_MAX_BYTES_CEILING);
  });
});
