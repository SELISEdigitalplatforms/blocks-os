import { describe, expect, it } from "vitest";
import {
  isInsideJsonString,
  payloadJsonError,
  payloadTokenInsert,
  quoteBareVarTokens,
} from "@/modules/logic/scheduler/utils/payload-var-token";

const TOKEN = "{{$VAR.data-source}}";

describe("isInsideJsonString", () => {
  it("is false after a colon and true between quotes", () => {
    const text = '{ "pp": , "q": "ab" }';
    expect(isInsideJsonString(text, text.indexOf(":") + 2)).toBe(false);
    expect(isInsideJsonString(text, text.indexOf('"ab"') + 2)).toBe(true);
  });

  it("does not end a string at an escaped quote", () => {
    const text = '{"a":"x\\"y"}';
    expect(isInsideJsonString(text, text.indexOf("y"))).toBe(true);
  });
});

describe("payloadTokenInsert", () => {
  it("quotes the token outside a string", () => {
    expect(payloadTokenInsert('{ "pp": }', 8, TOKEN)).toBe(`"${TOKEN}"`);
  });

  it("inserts the bare token inside a string", () => {
    expect(payloadTokenInsert('{ "pp": "Bearer " }', 16, TOKEN)).toBe(TOKEN);
  });
});

describe("quoteBareVarTokens", () => {
  it("wraps only the tokens outside strings", () => {
    expect(quoteBareVarTokens(`{"a": ${TOKEN}, "b": "x ${TOKEN}"}`)).toBe(`{"a": "${TOKEN}", "b": "x ${TOKEN}"}`);
  });
});

describe("payloadJsonError", () => {
  it("accepts empty, plain JSON and quoted tokens", () => {
    expect(payloadJsonError("")).toBeNull();
    expect(payloadJsonError('{"a":1}')).toBeNull();
    expect(payloadJsonError(`{"pp": "${TOKEN}"}`)).toBeNull();
  });

  it("names a bare token as the problem", () => {
    expect(payloadJsonError(`{\n  "pp": ${TOKEN}\n}`)).toBe("bare-token");
  });

  it("reports other broken JSON as invalid", () => {
    expect(payloadJsonError('{"a":')).toBe("invalid-json");
    expect(payloadJsonError(`{"a": ${TOKEN}`)).toBe("invalid-json");
  });
});
