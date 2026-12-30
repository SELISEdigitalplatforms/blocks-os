import { describe, expect, it } from "vitest";
import { buildCall } from "@/modules/logic/function-app/utils/playground/build-call";
import { parseCurl, shellWords } from "@/modules/logic/function-app/utils/playground/curl";
import { newDraft } from "@/modules/logic/function-app/utils/playground/model";
import { snippetFor } from "@/modules/logic/function-app/utils/playground/snippets";

const parse = (text: string) => {
  const result = parseCurl(text);
  if (!result.ok) throw new Error(result.error);
  return result;
};
const names = (rows: { name: string }[] | undefined) => (rows ?? []).map((row) => row.name);

describe("shellWords", () => {
  it("handles single quotes, double quotes, $'...' and backslash line breaks", () => {
    expect(
      shellWords(String.raw`curl -H 'a: b c' -d "x \"y\"" \
  $'it\'s\n' plain\ one`),
    ).toEqual(["curl", "-H", "a: b c", "-d", 'x "y"', "it's\n", "plain one"]);
  });

  it("answers null when a quote is not closed", () => {
    expect(shellWords("curl 'abc")).toBeNull();
    expect(shellWords('curl "abc')).toBeNull();
  });
});

describe("parseCurl", () => {
  it("reads method, headers, JSON body and the path after /api/fn", () => {
    const { patch } = parse(`curl -X PUT 'https://h.test/api/fn/orders/7?a=1&b=two' -H 'Content-Type: application/json' -H "x-tag: pg" --data-raw '{"qty":2}'`);
    expect(patch).toMatchObject({ method: "PUT", path: "/orders/7", bodyMode: "json", body: '{"qty":2}' });
    expect(patch.params?.map((row) => [row.name, row.value])).toEqual([
      ["a", "1"],
      ["b", "two"],
    ]);
    expect(names(patch.headers)).toEqual(["x-tag"]);
  });

  it("reads multi-line commands with backslashes and every data flag", () => {
    for (const flag of ["-d", "--data", "--data-raw", "--data-binary", "--data-ascii"]) {
      const { patch } = parse(`curl https://h.test/orders \\\n  -H 'Accept: */*' \\\n  ${flag} 'hello'`);
      expect(patch).toMatchObject({ method: "POST", path: "/orders", bodyMode: "text", body: "hello" });
    }
  });

  it("uses GET without data, HEAD for -I, and -X wins; attached forms work", () => {
    expect(parse("curl https://h.test/a").patch.method).toBe("GET");
    expect(parse("curl -I https://h.test/a").patch.method).toBe("HEAD");
    expect(parse("curl -XDELETE https://h.test/a").patch.method).toBe("DELETE");
    expect(parse("curl --request=PATCH --url=https://h.test/a").patch.method).toBe("PATCH");
  });

  it("does not import Authorization, Cookie, user:password, the project key or Bearer values, and says so", () => {
    const result = parse(
      `curl https://h.test/a -H 'Authorization: Bearer abc' -H 'COOKIE: s=1' -H 'x-blocks-key: K' -H 'x-t: bearer zzz' -H 'x-ok: 1' -u user:pass -b 'a=b'`,
    );
    expect(names(result.patch.headers)).toEqual(["x-ok"]);
    expect(result.removed).toEqual(expect.arrayContaining(["Authorization", "COOKIE", "user:password", "Cookie", "Bearer"]));
    expect(JSON.stringify(result.patch)).not.toMatch(/abc|zzz|s=1|pass/);
  });

  it("splits url-encoded data into fields and drops the matching Content-Type", () => {
    const { patch } = parse(`curl https://h.test/a -H 'Content-Type: application/x-www-form-urlencoded' -d 'a=1&b=x%20y'`);
    expect(patch.bodyMode).toBe("urlencoded");
    expect(patch.formFields?.map((row) => [row.name, row.value])).toEqual([
      ["a", "1"],
      ["b", "x y"],
    ]);
    expect(patch.headers).toEqual([]);
  });

  it("reads -F fields and leaves files out", () => {
    const result = parse(`curl https://h.test/up -F 'a=1' -F 'f=@/tmp/secret.txt'`);
    expect(result.patch.bodyMode).toBe("form");
    expect(result.patch.formFields?.map((row) => [row.name, row.value])).toEqual([
      ["a", "1"],
      ["f", ""],
    ]);
    expect(result.removed).toContain("file /tmp/secret.txt");
  });

  it("ignores flags that take a value, so the value is not read as the address", () => {
    expect(parse("curl -s -L -k --compressed -o out.json -A agent --max-time 5 https://h.test/a").patch.path).toBe("/a");
  });

  it("keeps {{variables}} and handles a bare path or a host only", () => {
    expect(parse("curl '{{base}}/orders/{{id}}'").patch.path).toBe("/orders/{{id}}");
    expect(parse("curl /orders").patch.path).toBe("/orders");
    expect(parse("curl https://h.test").patch.path).toBe("/");
    expect(parse("curl 'https://h.test?x=1'").patch.path).toBe("/");
  });

  it("answers a clear error for bad input", () => {
    expect(parseCurl("")).toEqual({ ok: false, error: "empty" });
    expect(parseCurl("wget https://h.test")).toEqual({ ok: false, error: "notCurl" });
    expect(parseCurl("curl -X POST")).toEqual({ ok: false, error: "noUrl" });
    expect(parseCurl("curl -X TRACE https://h.test/a")).toEqual({ ok: false, error: "badMethod" });
    expect(parseCurl("curl 'https://h.test/a")).toEqual({ ok: false, error: "unclosedQuote" });
    expect(parseCurl(`curl https://h.test/${"a".repeat(1_000_001)}`)).toEqual({ ok: false, error: "tooLong" });
  });

  it("a copied curl command imports back to the same request (round trip), and holds no token", () => {
    const draft = newDraft({ method: "POST", path: "/orders", bodyMode: "json", body: `{"note":"it's"}`, token: "tok" });
    const spec = buildCall(draft, new Map());
    const headers = { ...spec.headers, Authorization: "Bearer {{token}}" };
    const text = snippetFor("curl", { method: spec.method, url: `https://h.test/api/fn${spec.path}`, headers, body: spec.bodyText });
    const { patch, removed } = parse(text);
    expect(patch).toMatchObject({ method: "POST", path: "/orders", bodyMode: "json", body: `{"note":"it's"}` });
    expect(removed).toContain("Authorization");
  });
});
