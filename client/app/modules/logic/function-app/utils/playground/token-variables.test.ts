import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { buildCall, variableUsage } from "@/modules/logic/function-app/utils/playground/build-call";
import { addHistory, loadHistory, saveHistory } from "@/modules/logic/function-app/utils/playground/history";
import { newDraft } from "@/modules/logic/function-app/utils/playground/model";
import { toSavedInput } from "@/modules/logic/function-app/utils/playground/saved";
import { hideToken, snippetFor } from "@/modules/logic/function-app/utils/playground/snippets";
import { decodeJwt, isOtherProject, normalizeToken, secondsLeft, shortSpan, tokenVariable } from "@/modules/logic/function-app/utils/playground/token";
import { loadVariables, variableNameError, variableValues } from "@/modules/logic/function-app/utils/playground/variables";

const b64 = (value: object) => btoa(JSON.stringify(value)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
const jwt = (claims: object) => `${b64({ alg: "RS256", typ: "JWT" })}.${b64(claims)}.sig`;
const NOW_S = 1_800_000_000;
const SECRET = jwt({ sub: "u1", email: "ann@example.com", tenant_id: "T1", exp: NOW_S + 7200, iat: NOW_S - 60 });

describe("token text", () => {
  it("strips a leading Bearer (any case), spaces and line breaks", () => {
    expect(normalizeToken("  Bearer abc.def.ghi\n")).toBe("abc.def.ghi");
    expect(normalizeToken("bearer\tabc")).toBe("abc");
    expect(normalizeToken("BEARER abc")).toBe("abc");
    expect(normalizeToken("abc.\ndef.ghi ")).toBe("abc.def.ghi");
    expect(normalizeToken("Bearertoken")).toBe("Bearertoken");
  });

  it("knows a token that is exactly one {{variable}}", () => {
    expect(tokenVariable(" {{ token }} ")).toBe("token");
    expect(tokenVariable("{{a}}x")).toBeNull();
  });

  it("sends Authorization once with Bearer, also for a pasted 'Bearer x' and for a variable", () => {
    const values = variableValues([{ id: "1", name: "token", value: "Bearer abc" }]);
    expect(buildCall(newDraft({ authMode: "bearer", token: "Bearer  xyz " }), values).headers.Authorization).toBe("Bearer xyz");
    expect(buildCall(newDraft({ authMode: "bearer", token: "{{token}}" }), values).headers.Authorization).toBe("Bearer abc");
  });
});

describe("JWT summary", () => {
  it("reads user, project and times from the payload", () => {
    expect(decodeJwt(SECRET)).toEqual({ user: "ann@example.com", tenantId: "T1", expiresAt: NOW_S + 7200, issuedAt: NOW_S - 60 });
    expect(secondsLeft(decodeJwt(SECRET)!, NOW_S * 1000)).toBe(7200);
    expect(shortSpan(7200)).toBe("2 h");
  });

  it("an expired token has negative time left; another project is flagged", () => {
    const old = decodeJwt(jwt({ sub: "u1", tenant_id: "OTHER", exp: NOW_S - 90 }))!;
    expect(secondsLeft(old, NOW_S * 1000)).toBe(-90);
    expect(isOtherProject(old, "t1")).toBe(true);
    expect(isOtherProject(decodeJwt(SECRET)!, "t1")).toBe(false);
  });

  it("text that is not a JWT gives nothing", () => {
    expect(decodeJwt("not-a-token")).toBeNull();
    expect(decodeJwt("a.b.c")).toBeNull();
    expect(decodeJwt(`${b64({})}.${btoa("[1]")}.s`)).toBeNull();
  });
});

describe("the token is never stored or copied", () => {
  beforeEach(() => globalThis.localStorage.clear());
  afterEach(() => globalThis.localStorage.clear());

  it("not in saved requests, history or curl", () => {
    const draft = newDraft({ authMode: "bearer", token: SECRET, name: "x" });
    expect(JSON.stringify(toSavedInput(draft, "x", null))).not.toContain(SECRET);
    saveHistory("T1", "u", addHistory([], { id: "h", at: 1, request: draft, status: 200, label: "x", durationMs: 1 }));
    expect(JSON.stringify(loadHistory("T1", "u"))).not.toContain(SECRET);
    expect(JSON.stringify({ ...globalThis.localStorage })).not.toContain(SECRET);
    const spec = buildCall(draft, new Map());
    expect(spec.headers.Authorization).toBe(`Bearer ${SECRET}`);
    expect(snippetFor("curl", { method: "GET", url: "https://h/api/fn/x", headers: hideToken(spec.headers) })).not.toContain(SECRET);
  });
});

describe("variables", () => {
  it("old stored variables keep working: current value, else starting value", () => {
    globalThis.localStorage.setItem(
      "fn-playground-vars:T1:u",
      JSON.stringify([
        { id: "1", name: "a", initial: "start", current: "now" },
        { id: "2", name: "b", initial: "start", current: "" },
        { id: "3", name: "c", value: "new" },
      ]),
    );
    expect(loadVariables("T1", "u").map((item) => [item.name, item.value])).toEqual([["a", "now"], ["b", "start"], ["c", "new"]]);
    expect(loadVariables("T1", "other")).toEqual([]);
  });

  it("names: letters, digits, _ - . ; unique", () => {
    const all = [
      { id: "1", name: "a.b-c_1", value: "" },
      { id: "2", name: "a.b-c_1", value: "" },
      { id: "3", name: "bad name", value: "" },
      { id: "4", name: "", value: "" },
    ];
    expect(variableNameError(all[0], all)).toBe("duplicate");
    expect(variableNameError(all[2], all)).toBe("invalid");
    expect(variableNameError(all[3], all)).toBeNull();
    expect(variableNameError({ id: "9", name: "ok", value: "" }, all)).toBeNull();
  });

  it("shows where each {{name}} is used", () => {
    const draft = newDraft({ authMode: "bearer", path: "/o/{{id}}", token: "{{tok}}", body: "{{id}}", headers: [{ id: "h", name: "X", value: "{{id}}", enabled: true }] });
    expect(Object.fromEntries(variableUsage(draft))).toEqual({ id: ["address", "headers", "body"], tok: ["token"] });
  });
});
