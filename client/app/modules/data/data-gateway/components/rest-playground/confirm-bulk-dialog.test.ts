import { describe, expect, it } from "vitest";
import type { RestMethod } from "@/modules/data/data-gateway/rest/request-templates";
import { isBatchRequest, needsConfirm } from "@/modules/data/data-gateway/components/rest-playground/confirm-bulk-dialog";

const req = (method: RestMethod, path: string, query: [string, string][] = []) => ({ method, path, query });

describe("needsConfirm", () => {
  it("names bulk updates, bulk deletes and hard deletes", () => {
    expect(needsConfirm(req("POST", "/E:updateMany"))).toBe("bulk-update");
    expect(needsConfirm(req("POST", "/E:deleteMany"))).toBe("bulk-delete");
    expect(needsConfirm(req("POST", "/E:deleteMany", [["hardDelete", "true"]]))).toBe("bulk-hard-delete");
    expect(needsConfirm(req("DELETE", "/E/1", [["hardDelete", "true"]]))).toBe("hard-delete");
    expect(needsConfirm(req("DELETE", "/E/1", [["hardDelete", "TRUE"]]))).toBe("hard-delete");
    expect(needsConfirm(req("DELETE", "/E/1", [["HardDelete", " True "]]))).toBe("hard-delete");
  });

  it("fails closed: an encoded colon still asks", () => {
    expect(needsConfirm(req("POST", "/E%3AdeleteMany"))).toBe("bulk-delete");
    expect(needsConfirm(req("POST", "/E%3adeleteMany", [["hardDelete", "true"]]))).toBe("bulk-hard-delete");
    expect(needsConfirm(req("POST", "/E%3AupdateMany"))).toBe("bulk-update");
  });

  it("fails closed: every casing of the verb still asks, though the server would refuse it", () => {
    expect(needsConfirm(req("POST", "/E:DELETEMANY"))).toBe("bulk-delete");
    expect(needsConfirm(req("POST", "/E:DeleteMany", [["hardDelete", "true"]]))).toBe("bulk-hard-delete");
    expect(needsConfirm(req("POST", "/E:updatemany"))).toBe("bulk-update");
    expect(needsConfirm(req("POST", "/E%3A%55pdateMany"))).toBe("bulk-update");
    expect(needsConfirm(req("POST", "/E:deleteMany/"))).toBe("bulk-delete");
  });

  it("fails closed: a POST with an extra colon in the first segment asks as a bulk delete", () => {
    expect(needsConfirm(req("POST", "/E:x:deleteMany"))).toBe("bulk-delete");
  });

  it("does not ask for DELETE on a :deleteMany path, which the server answers 405", () => {
    expect(needsConfirm(req("DELETE", "/E:deleteMany"))).toBeNull();
  });

  it("fails closed: a POST whose first segment does not decode asks as a bulk delete", () => {
    expect(needsConfirm(req("POST", "/E%3A%zz"))).toBe("bulk-delete");
    expect(needsConfirm(req("POST", "/E%3A%E0%A4%A", [["hardDelete", "true"]]))).toBe("bulk-hard-delete");
  });

  // The server's bool parse also trims "\0" and every char.IsWhiteSpace character (U+0085 and so on) that a JS trim()
  // keeps, so hardDelete is hard unless it is blank or exactly "false" (R-V2-15). "1" is refused by the server anyway.
  it.each([
    ["true + NUL", "true\u0000", true],
    ["true + U+0085", "true\u0085", true],
    ["TRUE", "TRUE", true],
    ["1", "1", true],
    ["false", "false", false],
    ["' false '", " false ", false],
    ["empty", "", false],
  ])("fails closed: hardDelete=%s is hard: %s", (_label, value, hard) => {
    expect(needsConfirm(req("DELETE", "/E/1", [["hardDelete", value]]))).toBe(hard ? "hard-delete" : null);
    expect(needsConfirm(req("POST", "/E:deleteMany", [["hardDelete", value]]))).toBe(
      hard ? "bulk-hard-delete" : "bulk-delete",
    );
  });

  it("counts hardDelete=true only on DELETE and :deleteMany", () => {
    expect(needsConfirm(req("GET", "/E", [["hardDelete", "true"]]))).toBeNull();
    expect(needsConfirm(req("GET", "/E/1", [["hardDelete", "true"]]))).toBeNull();
    expect(needsConfirm(req("PATCH", "/E/1", [["hardDelete", "true"]]))).toBeNull();
    expect(needsConfirm(req("POST", "/E", [["hardDelete", "true"]]))).toBeNull();
    expect(needsConfirm(req("POST", "/E:updateMany", [["hardDelete", "true"]]))).toBe("bulk-update");
  });

  it("lets everything else through", () => {
    expect(needsConfirm(req("POST", "/E"))).toBeNull();
    expect(needsConfirm(req("DELETE", "/E/1"))).toBeNull();
    expect(needsConfirm(req("DELETE", "/E/1", [["hardDelete", "false"]]))).toBeNull();
    expect(needsConfirm(req("POST", "/E:query"))).toBeNull();
    expect(needsConfirm(req("POST", "/E:insertMany"))).toBeNull();
    expect(needsConfirm(req("POST", "/E:deleteManyx"))).toBeNull();
    expect(needsConfirm(req("POST", "/E/deleteMany"))).toBeNull();
    expect(needsConfirm(req("PATCH", "/E/1"))).toBeNull();
    expect(needsConfirm(req("PUT", "/E/1"))).toBeNull();
    expect(needsConfirm(req("GET", "/E"))).toBeNull();
    expect(needsConfirm(req("GET", "/E:deleteMany"))).toBeNull();
  });
});

describe("needsConfirm: a batch, POST :batch", () => {
  const batch = (body: unknown, query: [string, string][] = []) => ({
    method: "POST" as const,
    path: ":batch",
    query,
    body: typeof body === "string" ? body : JSON.stringify(body),
  });
  const ops = (...operations: unknown[]) => batch({ atomic: true, operations });

  it("lets a batch of inserts and upserts through", () => {
    expect(needsConfirm(ops({ op: "insert", schema: "E", input: {} }, { op: "upsert", schema: "E", itemId: "a", input: {} })))
      .toBeNull();
    expect(needsConfirm(ops())).toBeNull();
  });

  it("asks a bulk update for any update", () => {
    expect(needsConfirm(ops({ op: "insert", schema: "E", input: {} }, { op: "update", schema: "E", where: {}, input: {} })))
      .toBe("bulk-update");
  });

  it("asks a bulk delete for any delete, which wins over an update", () => {
    expect(needsConfirm(ops({ op: "delete", schema: "E", where: {} }))).toBe("bulk-delete");
    expect(needsConfirm(ops({ op: "delete", schema: "E", where: {}, hardDelete: false }))).toBe("bulk-delete");
    expect(needsConfirm(ops({ op: "update", schema: "E", where: {} }, { op: "delete", schema: "E", where: {} }))).toBe(
      "bulk-delete",
    );
    expect(needsConfirm(ops({ op: "delete", schema: "E", where: {} }, { op: "update", schema: "E", where: {} }))).toBe(
      "bulk-delete",
    );
  });

  it("asks a bulk hard delete for any delete with hardDelete, the strongest kind", () => {
    expect(
      needsConfirm(
        ops(
          { op: "delete", schema: "E", where: {} },
          { op: "delete", schema: "E", where: {}, hardDelete: true },
          { op: "update", schema: "E", where: {} },
        ),
      ),
    ).toBe("bulk-hard-delete");
    // Fails closed: a non-boolean hardDelete counts as hard (the server refuses it anyway).
    expect(needsConfirm(ops({ op: "delete", schema: "E", where: {}, hardDelete: "true" }))).toBe("bulk-hard-delete");
  });

  it("fails closed: an op in another casing still asks", () => {
    expect(needsConfirm(ops({ op: "DELETE", schema: "E", where: {} }))).toBe("bulk-delete");
    expect(needsConfirm(ops({ op: "Update", schema: "E", where: {} }))).toBe("bulk-update");
  });

  it.each([
    ["invalid JSON", "{"],
    ["an array", "[]"],
    ["no operations", "{}"],
    ["operations not an array", '{"operations":{}}'],
    ["an operation that is not an object", '{"operations":[1]}'],
    ["an operation without an op", '{"operations":[{"schema":"E"}]}'],
    ["an op that is not text", '{"operations":[{"op":1}]}'],
  ])("fails closed: a body it can't read (%s) asks as a bulk delete", (_label, body) => {
    expect(needsConfirm(batch(body))).toBe("bulk-delete");
  });

  it("keeps a readable hard delete over an unreadable operation", () => {
    expect(needsConfirm(ops(1, { op: "delete", schema: "E", where: {}, hardDelete: true }))).toBe("bulk-hard-delete");
  });

  it("does not ask for a batch without a body, which deletes nothing", () => {
    expect(needsConfirm({ method: "POST", path: ":batch", query: [] })).toBeNull();
  });

  it("reads the batch body only on POST :batch", () => {
    const body = JSON.stringify({ operations: [{ op: "delete", schema: "E", where: {} }] });
    expect(needsConfirm({ method: "PUT", path: ":batch", query: [], body })).toBeNull();
    expect(needsConfirm({ method: "POST", path: "/E", query: [], body })).toBeNull();
  });

  it("recognises a batch request", () => {
    expect(isBatchRequest({ method: "POST", path: ":batch" })).toBe(true);
    expect(isBatchRequest({ method: "PUT", path: ":batch" })).toBe(false);
    expect(isBatchRequest({ method: "POST", path: "/E:deleteMany" })).toBe(false);
  });
});
