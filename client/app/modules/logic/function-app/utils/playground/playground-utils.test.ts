import { beforeEach, describe, expect, it } from "vitest";
import { runTests } from "@/modules/logic/function-app/utils/playground/assertions";
import { buildCall } from "@/modules/logic/function-app/utils/playground/build-call";
import { deployedFunctions, draftOfEntry, schemaLines } from "@/modules/logic/function-app/utils/playground/collections";
import { addHistory, loadHistory, saveHistory, type IHistoryEntry } from "@/modules/logic/function-app/utils/playground/history";
import { fillPath, routeParamList, addressOf, changesData, newDraft, normalizeAuthMode, routeParams, splitAddress, textToRows, type IKeyValue } from "@/modules/logic/function-app/utils/playground/model";
import { draftOfSaved, toSavedInput } from "@/modules/logic/function-app/utils/playground/saved";
import { hideToken, snippetFor, SNIPPET_LANGUAGES } from "@/modules/logic/function-app/utils/playground/snippets";
import { missingVariables, substitute, variableValues } from "@/modules/logic/function-app/utils/playground/variables";

const SECRET = "secret-token-123";
const ORDERS = "/orders/:id";
const row = (name: string, value: string, enabled = true): IKeyValue => ({ id: name, name, value, enabled });
const values = variableValues([
  { id: "1", name: "orderId", initial: "o-1", current: "" },
  { id: "2", name: "include", initial: "items", current: "items,totals" },
]);

describe("variables", () => {
  it("fills {{name}} with the current value, else the starting value, and leaves unknown names", () => {
    expect(substitute("/o/{{orderId}}?i={{ include }}&x={{nope}}", values)).toBe("/o/o-1?i=items,totals&x={{nope}}");
    expect(missingVariables(["{{nope}} {{orderId}}"], values)).toEqual(["nope"]);
  });
});

const OPTIONAL_PATH = "/start/:id?";

describe("request model", () => {
  it("finds route params once and splits a typed query into rows", () => {
    expect(routeParams("/orders/:id/items/:itemId/:id")).toEqual(["id", "itemId"]);
    const { path, params } = splitAddress("/orders?limit=5&q=a b");
    expect(path).toBe("/orders");
    expect(params?.map((item) => [item.name, item.value])).toEqual([["limit", "5"], ["q", "a b"]]);
    expect(addressOf({ path: "/orders", params: [row("a", "1"), row("b", "2", false)] })).toBe("/orders?a=1");
  });

  it("optional :name? params: listed as optional, dropped from the URL when empty, kept apart from the query", () => {
    expect(routeParamList(OPTIONAL_PATH)).toEqual([{ name: "id", optional: true }]);
    expect(routeParamList("/a/:b/:c?")).toEqual([{ name: "b", optional: false }, { name: "c", optional: true }]);
    expect(routeParams("/start/:id?x=1")).toEqual(["id"]);
    expect(fillPath(OPTIONAL_PATH, {})).toBe("/start");
    expect(fillPath(OPTIONAL_PATH, { id: "4 2" })).toBe("/start/4%202");
    expect(fillPath("/a/:b?/:c?", { c: "2" })).toBe("/a");
    expect(fillPath("/a/:b?/:c?", { b: "1", c: "2" })).toBe("/a/1/2");
    expect(fillPath("/a/:b", {})).toBe("/a/:b");
    const typed = splitAddress(OPTIONAL_PATH);
    expect(typed.path).toBe(OPTIONAL_PATH);
    expect(typed.params).toBeNull();
    expect(splitAddress("/start/:id??x=1").path).toBe(OPTIONAL_PATH);
    expect(splitAddress("/start/:id?x=1").path).toBe("/start/:id");
  });

  it("bulk edit reads name: value lines and // turns a row off", () => {
    expect(textToRows("x-a: 1\n// x-b: 2\nbroken").map((item) => [item.name, item.value, item.enabled])).toEqual([
      ["x-a", "1", true],
      ["x-b", "2", false],
    ]);
  });

  it("asks before calls that can change data only", () => {
    expect(changesData({ kind: "http", method: "GET" })).toBe(false);
    expect(changesData({ kind: "http", method: "DELETE" })).toBe(true);
    expect(changesData({ kind: "action", method: "GET" })).toBe(true);
  });
});

describe("buildCall", () => {
  it("leaves out an optional path param that has no value, and fills it when set", () => {
    const base = { method: "GET" as const, path: OPTIONAL_PATH, authMode: "none" as const };
    expect(buildCall(newDraft(base), values).path).toBe("/start");
    expect(buildCall(newDraft({ ...base, pathValues: { id: "42" } }), values).path).toBe("/start/42");
  });

  it("fills path params and variables, keeps only enabled params, and sets JSON content type", () => {
    const spec = buildCall(
      newDraft({
        method: "POST",
        path: ORDERS,
        pathValues: { id: "{{orderId}}" },
        params: [row("include", "{{include}}"), row("debug", "true", false)],
        bodyMode: "json",
        body: '{"id":"{{orderId}}"}',
      }),
      values,
    );
    expect(spec.path).toBe("/orders/o-1?include=items%2Ctotals");
    expect(spec.headers["Content-Type"]).toBe("application/json");
    expect(spec.body).toBe('{"id":"o-1"}');
  });

  it("adds the Bearer token only in bearer mode, and GET sends no body", () => {
    const withToken = buildCall(newDraft({ method: "GET", authMode: "bearer", token: SECRET, bodyMode: "json", body: "{}" }), values);
    expect(withToken.headers.Authorization).toBe(`Bearer ${SECRET}`);
    expect(withToken.body).toBeUndefined();
    expect(buildCall(newDraft({ authMode: "none", token: SECRET }), values).headers.Authorization).toBeUndefined();
  });

  it("an old saved or history request in the removed cookie mode opens as Bearer token", () => {
    expect(newDraft().authMode).toBe("bearer");
    expect(newDraft({ authMode: "cookie" as never }).authMode).toBe("bearer");
    expect(newDraft({ authMode: "none" }).authMode).toBe("none");
    expect(normalizeAuthMode("cookie")).toBe("bearer");
    expect(normalizeAuthMode(undefined)).toBe("bearer");
    expect(draftOfSaved({ ...toSavedInput(newDraft(), "Old", null), authMode: "cookie" as never, id: "s1", version: 1 } as never).authMode).toBe("bearer");
  });

  it("sends form fields as url-encoded text", () => {
    const spec = buildCall(newDraft({ method: "POST", bodyMode: "urlencoded", formFields: [row("a", "1 2"), row("b", "x", false)] }), values);
    expect(String(spec.body)).toBe("a=1+2");
    expect(spec.headers["Content-Type"]).toBe("application/x-www-form-urlencoded");
  });
});

describe("tests (assertions)", () => {
  const subject = { status: 201, durationMs: 38, body: '{"id":"6750","total":34.5,"items":[{"sku":"A"}]}' };
  it("checks status, body paths and time, and reports what was found", () => {
    const results = runTests(
      [
        { id: "1", kind: "status", path: "", value: "201" },
        { id: "2", kind: "exists", path: "body.items.0.sku", value: "" },
        { id: "3", kind: "equals", path: "total", value: "34.5" },
        { id: "4", kind: "time", path: "", value: "30" },
        { id: "5", kind: "exists", path: "body.missing", value: "" },
      ],
      subject,
    );
    expect(results.map((result) => result.passed)).toEqual([true, true, true, false, false]);
    expect(results[3].actual).toBe("38 ms");
  });

  it("a body that is not JSON fails body checks instead of throwing", () => {
    expect(runTests([{ id: "1", kind: "exists", path: "body.id", value: "" }], { ...subject, body: "<html>" })[0].passed).toBe(false);
  });
});

describe("code snippets", () => {
  const input = { method: "POST", url: "https://h/api/fn/orders", headers: { "x-blocks-key": "T1", Authorization: `Bearer ${SECRET}`, "Content-Type": "application/json" }, body: '{"a":1}' };
  it("every language has the method, address and body, and the token is hidden unless asked for", () => {
    SNIPPET_LANGUAGES.forEach((language) => {
      const code = snippetFor(language, { ...input, headers: hideToken(input.headers) });
      expect(code).toContain("https://h/api/fn/orders");
      expect(code.toUpperCase()).toContain("POST");
      expect(code).toContain("x-blocks-key");
      expect(code).not.toContain(SECRET);
      expect(code).toContain("{{token}}");
    });
    expect(snippetFor("curl", input)).toContain(SECRET);
  });

  it("curl escapes single quotes in the body", () => {
    expect(snippetFor("curl", { ...input, body: "it's" })).toContain(String.raw`'it'\''s'`);
  });
});

describe("history and saved requests keep no sign-in data", () => {
  beforeEach(() => globalThis.localStorage.clear());

  const sent = newDraft({
    authMode: "bearer",
    token: SECRET,
    headers: [row("Authorization", `Bearer ${SECRET}`), row("x-tag", "pg"), row("x-auth", `bearer ${SECRET}`)],
    params: [row("token", `Bearer ${SECRET}`)],
  });

  it("history drops the token and Authorization / Bearer values, per user and project", () => {
    const entry: IHistoryEntry = { id: "h1", at: Date.now(), request: sent, status: 200, label: "", durationMs: 5 };
    saveHistory("T1", "u1", addHistory([], entry));
    expect(JSON.stringify(globalThis.localStorage)).not.toContain(SECRET);
    expect(loadHistory("T1", "u1")[0].request.headers.map((item) => item.name)).toEqual(["x-tag"]);
    expect(loadHistory("T1", "u2")).toEqual([]);
  });

  it("history forgets entries older than 30 days", () => {
    const old: IHistoryEntry = { id: "h0", at: Date.now() - 31 * 24 * 3600 * 1000, request: newDraft(), status: 200, label: "", durationMs: 1 };
    saveHistory("T1", "u1", [old]);
    expect(loadHistory("T1", "u1")).toEqual([]);
  });

  it("a saved request carries the auth mode but never the token", () => {
    const input = toSavedInput(sent, "Order", null);
    expect(input.authMode).toBe("bearer");
    expect(JSON.stringify(input)).not.toContain(SECRET);
  });

  it("a saved request holds only the request: no tests, settings, token or answer", () => {
    const withExtras = { ...sent, tests: [{ id: "t", kind: "status" as const, path: "", value: "200" }], settings: { timeoutMs: 5000, followRedirects: false } };
    const input = toSavedInput(withExtras, "Order", "f1");
    expect(Object.keys(input).sort((a, b) => a.localeCompare(b))).toEqual(
      ["actionName", "authMode", "body", "bodyMode", "folderId", "formFields", "functionId", "headers", "kind", "method", "name", "params", "path", "scheduleIndex"].sort((a, b) => a.localeCompare(b)),
    );
  });

  it("an old saved request with tests, settings and examples still opens", () => {
    const old = { id: "s1", version: 3, name: "n", folderId: null, kind: "http", functionId: null, method: "GET", path: "/x", params: [], headers: [], bodyMode: "none", body: "", formFields: [], authMode: "none", tests: [{ kind: "status" }], settings: { timeoutMs: 1, followRedirects: false }, examples: [{ name: "e" }] };
    const draft = draftOfSaved(old as unknown as Parameters<typeof draftOfSaved>[0]);
    expect(draft.path).toBe("/x");
    expect(draft.tests).toEqual([]);
  });
});

describe("collections", () => {
  it("lists routes, actions, schedules and WebSocket of the live version, and the expected input", () => {
    const snapshot = new Map([
      ["functions/create-order.ts", "x"],
      [".blocks/functions/create-order.json", JSON.stringify({ routes: [{ method: "POST", path: "/orders" }], schema: { type: "object", properties: { qty: { type: "number" } } } })],
      ["functions/signup.ts", "x"],
      [".blocks/functions/signup.json", JSON.stringify({ triggers: ["action", "schedule", "websocket"], actions: ["user.signed-up"], schedules: [{ cron: "0 2 * * *" }] })],
    ]);
    const [create, signup] = deployedFunctions(snapshot);
    expect(create.entries.map((entry) => `${entry.kind} ${entry.label}`)).toEqual(["http POST"]);
    expect(schemaLines(create.schema)).toEqual(["qty: number"]);
    expect(signup.entries.map((entry) => entry.kind)).toEqual(["action", "schedule", "websocket"]);
    expect(deployedFunctions(null)).toEqual([]);
  });

  it("a new tab starts with Key only for a public function and a Bearer token for a private one (or no settings)", () => {
    const snapshot = new Map([
      ["functions/hello.ts", "x"],
      [".blocks/functions/hello.json", JSON.stringify({ visibility: "public" })],
      ["functions/orders.ts", "x"],
      [".blocks/functions/orders.json", JSON.stringify({ visibility: "private" })],
      ["functions/plain.ts", "x"],
    ]);
    const [hello, orders, plain] = deployedFunctions(snapshot);
    expect(draftOfEntry(hello, hello.entries[0]).authMode).toBe("none");
    expect(draftOfEntry(orders, orders.entries[0]).authMode).toBe("bearer");
    expect(draftOfEntry(plain, plain.entries[0]).authMode).toBe("bearer");
  });

  it("a saved request keeps its stored auth mode", () => {
    const saved = { id: "s1", version: 1, name: "n", folderId: null, kind: "http", functionId: "hello", method: "GET", path: "/hello", params: [], headers: [], bodyMode: "none", body: "", formFields: [], authMode: "bearer", tests: [] };
    expect(draftOfSaved(saved as unknown as Parameters<typeof draftOfSaved>[0]).authMode).toBe("bearer");
  });
});
