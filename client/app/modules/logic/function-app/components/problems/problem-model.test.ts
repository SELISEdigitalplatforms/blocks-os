import { describe, expect, it } from "vitest";
import { countProblems, groupByFile, problemsFromSecurity } from "@/modules/logic/function-app/components/problems/problem-model";
import type { ICodeScanFinding } from "@/modules/logic/function-app/types/security-scan.types";

const GROUP = "Security check · version v7";
const ORDERS = "functions/orders.ts";
const finding = (overrides: Partial<ICodeScanFinding>): ICodeScanFinding => ({
  ruleId: "no-eval",
  severity: "warning",
  path: ORDERS,
  line: 3,
  message: "Do not run text as code.",
  fix: "Parse the input instead.",
  ...overrides,
});

describe("problemsFromSecurity", () => {
  it("shows the message as main text, the rule small, and opens the file at the line", () => {
    const [problem] = problemsFromSecurity([finding({})], GROUP);

    expect(problem).toMatchObject({
      message: "Do not run text as code. Parse the input instead.",
      code: "no-eval",
      path: ORDERS,
      line: 3,
      source: "security",
      group: GROUP,
    });
  });

  it("is counted in the status bar and listed under its own group, after the files", () => {
    const problems = [
      ...problemsFromSecurity([finding({ severity: "error" }), finding({ line: 9 })], GROUP),
      { id: "x", severity: "error" as const, message: "TS", source: "code" as const, path: ORDERS, line: 1, column: 1 },
    ];

    expect(countProblems(problems)).toEqual({ errors: 2, warnings: 1 });
    const groups = groupByFile(problems);
    expect(groups.map((group) => group.group ?? group.path)).toEqual([ORDERS, GROUP]);
    expect(groups[1].items).toHaveLength(2);
  });
});
