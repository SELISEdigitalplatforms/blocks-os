import type { IRequestTest } from "@/modules/logic/function-app/utils/playground/model";

/** What a test checks against: the answer of one call. */
export interface ITestSubject {
  status: number;
  durationMs: number;
  body: string;
}

export interface ITestResult {
  test: IRequestTest;
  passed: boolean;
  /** What was found (status, value, time), to show next to a failed check. */
  actual: string;
}

const MISSING = Symbol("missing");

const parseBody = (body: string): unknown => {
  try {
    return JSON.parse(body);
  } catch {
    return MISSING;
  }
};

/** The value at `body.items.0.sku` (the `body.` start is optional); MISSING when any step is not there. */
export const valueAt = (root: unknown, path: string): unknown => {
  const steps = path.trim().replace(/^body(\.|$)/, "").split(".").filter(Boolean);
  let current: unknown = root;
  for (const step of steps) {
    if (current === null || typeof current !== "object" || !(step in current)) return MISSING;
    current = (current as Record<string, unknown>)[step];
  }
  return current;
};

const asText = (value: unknown) => (typeof value === "string" ? value : JSON.stringify(value));

/** Equal when the text matches the value, or the text read as JSON matches it (`34.5`, `true`, `"a"`). */
const sameValue = (value: unknown, expected: string) => {
  if (asText(value) === expected) return true;
  try {
    return JSON.stringify(JSON.parse(expected)) === JSON.stringify(value);
  } catch {
    return false;
  }
};

const checkBody = (test: IRequestTest, json: unknown): ITestResult => {
  const value = json === MISSING ? MISSING : valueAt(json, test.path);
  if (value === MISSING) return { test, passed: false, actual: "missing" };
  if (test.kind === "exists") return { test, passed: true, actual: asText(value) };
  return { test, passed: sameValue(value, test.value.trim()), actual: asText(value) };
};

/** Runs the checks of a request against one answer, in order. */
export const runTests = (tests: readonly IRequestTest[], subject: ITestSubject): ITestResult[] => {
  let json: unknown = MISSING;
  let parsed = false;
  return tests.map((test) => {
    if (test.kind === "status") return { test, passed: subject.status === Number(test.value), actual: String(subject.status) };
    if (test.kind === "time") return { test, passed: subject.durationMs < Number(test.value), actual: `${subject.durationMs} ms` };
    if (!parsed) {
      json = parseBody(subject.body);
      parsed = true;
    }
    return checkBody(test, json);
  });
};
