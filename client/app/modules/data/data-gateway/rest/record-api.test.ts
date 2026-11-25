import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const runtimeEnv = vi.hoisted(() => ({
  values: { BLOCKS_X_BLOCKS_KEY: "key-123" } as Record<string, string>,
}));

vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: (key: string) => runtimeEnv.values[key] ?? "",
}));

const getMockData = vi.hoisted(() => vi.fn());
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { getMockData },
}));

import {
  deleteRecord,
  getRecord,
  recordPath,
  updateRecord,
} from "@/modules/data/data-gateway/rest/record-api";

const BASE = `${window.location.origin}/api/data/gateway`;

const reply = (status: number, body = "", headers: Record<string, string> = {}) =>
  new Response(body, { status, headers });

const problemReply = (status: number, problem: Record<string, unknown>) =>
  reply(status, JSON.stringify(problem), { "Content-Type": "application/problem+json" });

const fetchMock = vi.fn();

/** The URL and init of the nth fetch call. */
const call = (index = 0) => {
  const [url, init] = fetchMock.mock.calls[index] as [string, RequestInit];
  return { url, init, headers: init.headers as Record<string, string> };
};

beforeEach(() => {
  fetchMock.mockReset();
  getMockData.mockReset();
  vi.stubGlobal("fetch", fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("recordPath", () => {
  it("H3: puts the entity and the encoded id under the gateway base", () => {
    expect(recordPath("Order", "a1")).toBe("/Order/a1");
  });

  it.each([
    ["a space", "a b", "/Order/a%20b"],
    ["a slash", "a/b", "/Order/a%2Fb"],
    ["a question mark and hash", "a?b#c", "/Order/a%3Fb%23c"],
    ["unicode", "é中", "/Order/%C3%A9%E4%B8%AD"],
  ])("H3: encodes an id with %s as one segment", (_label, id, path) => {
    expect(recordPath("Order", id)).toBe(path);
  });
});

describe("getRecord", () => {
  it("H3: sends one GET with the select names joined by commas", async () => {
    fetchMock.mockResolvedValue(reply(200, '{"ItemId":"a1","Title":"Old"}'));

    const result = await getRecord("Order", "a1", ["ItemId", "Title", "Count"]);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const { url, init, headers } = call();
    expect(url).toBe(`${BASE}/Order/a1?select=ItemId,Title,Count`);
    expect(init.method).toBe("GET");
    expect(init.body).toBeUndefined();
    expect(init.credentials).toBe("include");
    expect(headers["x-blocks-key"]).toBe("key-123");
    expect(headers["Content-Type"]).toBeUndefined();
    expect(result).toEqual({
      ok: true,
      record: { ItemId: "a1", Title: "Old" },
      bodyText: '{"ItemId":"a1","Title":"Old"}',
    });
  });

  it("H3: sends no query string when nothing is selected", async () => {
    fetchMock.mockResolvedValue(reply(200, "{}"));
    await getRecord("Order", "a1", []);
    expect(call().url).toBe(`${BASE}/Order/a1`);
  });

  it.each([
    ["a space", "a b", "a%20b"],
    ["a slash", "a/b", "a%2Fb"],
    ["unicode", "é", "%C3%A9"],
  ])("H3: encodes an id with %s in the URL", async (_label, id, encoded) => {
    fetchMock.mockResolvedValue(reply(200, "{}"));
    await getRecord("Order", id, ["Title"]);
    expect(call().url).toBe(`${BASE}/Order/${encoded}?select=Title`);
  });

  it("keeps the raw body text, so number tokens stay as written", async () => {
    fetchMock.mockResolvedValue(reply(200, '{"Big":9007199254740993}'));
    const result = await getRecord("Order", "a1", ["Big"]);
    expect(result.ok && result.bodyText).toBe('{"Big":9007199254740993}');
  });

  it.each([
    ["a non-JSON body", "<html>oops</html>"],
    ["a JSON array", "[1,2]"],
    ["the null literal", "null"],
    ["a JSON string", '"text"'],
  ])("reports a 200 with %s as a status failure", async (_label, body) => {
    fetchMock.mockResolvedValue(reply(200, body));
    expect(await getRecord("Order", "a1", ["Title"])).toEqual({
      ok: false,
      kind: "status",
      status: 200,
      problem: null,
    });
  });

  it("reports a problem+json 404 as a status failure with the problem", async () => {
    fetchMock.mockResolvedValue(
      problemReply(404, {
        status: 404,
        title: "Not Found",
        detail: "No record with this id was found.",
      }),
    );
    expect(await getRecord("Order", "a1", ["Title"])).toEqual({
      ok: false,
      kind: "status",
      status: 404,
      problem: { title: "Not Found", detail: "No record with this id was found.", errors: [] },
    });
  });

  it("reports aborted when its signal is aborted", async () => {
    const controller = new AbortController();
    fetchMock.mockImplementation((_url: string, init: RequestInit) => {
      controller.abort();
      expect(init.signal).toBe(controller.signal);
      return Promise.reject(new DOMException("The operation was aborted.", "AbortError"));
    });
    expect(await getRecord("Order", "a1", ["Title"], controller.signal)).toEqual({
      ok: false,
      kind: "aborted",
    });
  });

  it("reports no-response when fetch fails", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    expect(await getRecord("Order", "a1", ["Title"])).toEqual({ ok: false, kind: "no-response" });
  });
});

describe("updateRecord", () => {
  it("H6: sends one PATCH with Content-Type application/json and exactly the given body", async () => {
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));
    const body = '{"Title":"New","Big":9007199254740993}';

    expect(await updateRecord("Order", "a b", body)).toEqual({ ok: true });

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const { url, init, headers } = call();
    expect(url).toBe(`${BASE}/Order/a%20b`);
    expect(init.method).toBe("PATCH");
    expect(headers["Content-Type"]).toBe("application/json");
    expect(init.body).toBe(body);
    expect(init.signal).toBeUndefined();
  });

  it.each([200, 201, 299])("treats %s as success", async (status) => {
    fetchMock.mockResolvedValue(reply(status, "{}"));
    expect(await updateRecord("Order", "a1", '{"Title":"x"}')).toEqual({ ok: true });
  });

  it("treats a 204 without a body as success", async () => {
    fetchMock.mockResolvedValue(new Response(null, { status: 204 }));
    expect(await updateRecord("Order", "a1", '{"Title":"x"}')).toEqual({ ok: true });
  });

  it("C20: reports a problem+json 400 with its field errors", async () => {
    fetchMock.mockResolvedValue(
      problemReply(400, {
        status: 400,
        title: "Bad Request",
        detail: "Validation failed",
        code: "VALIDATION_ERROR",
        errors: [{ field: "Extra", message: "Unknown field", validationType: "Unknown" }],
      }),
    );
    expect(await updateRecord("Order", "a1", '{"Extra":1}')).toEqual({
      ok: false,
      kind: "status",
      status: 400,
      problem: {
        code: "VALIDATION_ERROR",
        title: "Bad Request",
        detail: "Validation failed",
        errors: [{ field: "Extra", message: "Unknown field", type: "Unknown" }],
      },
    });
  });

  it("reads the traceId of a 500", async () => {
    fetchMock.mockResolvedValue(
      problemReply(500, {
        status: 500,
        title: "Server Error",
        detail: "Boom",
        traceId: "00-abc-01",
      }),
    );
    expect(await updateRecord("Order", "a1", '{"Title":"x"}')).toEqual({
      ok: false,
      kind: "status",
      status: 500,
      problem: { title: "Server Error", detail: "Boom", errors: [] },
      traceId: "00-abc-01",
    });
  });

  it.each([
    ["a non-JSON body", "Bad gateway"],
    ["a non-object body", "42"],
    ["an empty traceId", '{"traceId":""}'],
    ["a non-string traceId", '{"traceId":7}'],
  ])("leaves traceId out for %s", async (_label, body) => {
    fetchMock.mockResolvedValue(reply(502, body));
    const result = await updateRecord("Order", "a1", "{}");
    expect(result).toEqual({ ok: false, kind: "status", status: 502, problem: null });
    expect(result).not.toHaveProperty("traceId");
  });

  it("C4: on 401 refreshes the session once and retries once", async () => {
    fetchMock.mockResolvedValueOnce(reply(401)).mockResolvedValueOnce(reply(200, "{}"));
    getMockData.mockResolvedValue({});

    expect(await updateRecord("Order", "a1", '{"Title":"x"}')).toEqual({ ok: true });

    expect(getMockData).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(call(1).init.method).toBe("PATCH");
    expect(call(1).init.body).toBe('{"Title":"x"}');
  });

  it("C4: reports a second 401 with its detail, without a third request", async () => {
    fetchMock
      .mockResolvedValueOnce(reply(401))
      .mockResolvedValueOnce(
        problemReply(401, { status: 401, title: "Unauthorized", detail: "Session ended" }),
      );
    getMockData.mockResolvedValue({});

    expect(await updateRecord("Order", "a1", '{"Title":"x"}')).toMatchObject({
      ok: false,
      kind: "status",
      status: 401,
      problem: { detail: "Session ended" },
    });
    expect(getMockData).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it("C6: reports no-response when the PATCH gets no answer", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    expect(await updateRecord("Order", "a1", "{}")).toEqual({ ok: false, kind: "no-response" });
  });
});

describe("deleteRecord", () => {
  it("H9/C14: sends one DELETE with no query string and no body", async () => {
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));

    expect(await deleteRecord("Order", "a1")).toEqual({ ok: true });

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const { url, init, headers } = call();
    expect(url).toBe(`${BASE}/Order/a1`);
    expect(url).not.toContain("?");
    expect(url).not.toContain("hardDelete");
    expect(init.method).toBe("DELETE");
    expect(init.body).toBeUndefined();
    expect(headers["Content-Type"]).toBeUndefined();
    expect(init.signal).toBeUndefined();
  });

  it("H9: encodes the id as one segment", async () => {
    fetchMock.mockResolvedValue(reply(200, "{}"));
    await deleteRecord("Order", "x/y z");
    expect(call().url).toBe(`${BASE}/Order/x%2Fy%20z`);
  });

  it("C3: reports a 404 with its problem", async () => {
    fetchMock.mockResolvedValue(
      problemReply(404, { status: 404, title: "Not Found", detail: "Gone" }),
    );
    expect(await deleteRecord("Order", "a1")).toMatchObject({
      ok: false,
      kind: "status",
      status: 404,
    });
  });

  it("C6: reports no-response when the DELETE gets no answer", async () => {
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    expect(await deleteRecord("Order", "a1")).toEqual({ ok: false, kind: "no-response" });
  });

  it("C4: on 401 refreshes once and retries once", async () => {
    fetchMock.mockResolvedValueOnce(reply(401)).mockResolvedValueOnce(reply(200, "{}"));
    getMockData.mockResolvedValue({});
    expect(await deleteRecord("Order", "a1")).toEqual({ ok: true });
    expect(getMockData).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });
});

describe("C15: unsafe ids are refused without a network call", () => {
  it.each([".", ".."])("C15: %j gives path-refused for GET, PATCH and DELETE", async (id) => {
    expect(await getRecord("Order", id, ["Title"])).toEqual({ ok: false, kind: "path-refused" });
    expect(await updateRecord("Order", id, '{"Title":"x"}')).toEqual({
      ok: false,
      kind: "path-refused",
    });
    expect(await deleteRecord("Order", id)).toEqual({ ok: false, kind: "path-refused" });
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("C15: an id with a lone surrogate gives path-refused instead of throwing", async () => {
    const id = "a\uD800";
    await expect(getRecord("Order", id, ["Title"])).resolves.toEqual({
      ok: false,
      kind: "path-refused",
    });
    await expect(updateRecord("Order", id, "{}")).resolves.toEqual({
      ok: false,
      kind: "path-refused",
    });
    await expect(deleteRecord("Order", id)).resolves.toEqual({ ok: false, kind: "path-refused" });
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("reports a fetch that throws synchronously as no-response", async () => {
    fetchMock.mockImplementation(() => {
      throw new Error("unexpected");
    });
    expect(await getRecord("Order", "a1", ["Title"])).toEqual({ ok: false, kind: "no-response" });
  });
});
