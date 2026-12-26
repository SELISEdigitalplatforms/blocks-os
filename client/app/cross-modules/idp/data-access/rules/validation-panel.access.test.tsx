import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

vi.mock("../gateway/hooks/use-configuration", () => ({
  useSavePlatformValidation: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));

import { ValidationPanel } from "./validation-panel";
import { VALIDATION_TYPE } from "./validation-rules.util";
import type { ISchemaFieldValidation } from "./rules.types";

const rule = {
  type: VALIDATION_TYPE.NotEmpty,
  value: "",
  secondaryValue: "",
  errorMessage: "Needed",
  isActive: true,
} as unknown as ISchemaFieldValidation;

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <ValidationPanel
        schemaId="s1"
        fieldName="Name"
        fieldType="String"
        initialRules={[rule]}
        variables={{ schemaName: "Role", fields: {} }}
      />
    </WithGrants>,
  );

const buttons = () =>
  screen.getAllByRole("button").map((b) => b.getAttribute("aria-label") ?? b.textContent);

describe("ValidationPanel access (SPEC37 Appendix B)", () => {
  it("view only: the rules show, without edit, delete or add", () => {
    renderAs(["data-access::view"]);
    expect(screen.getByText("Needed")).toBeTruthy();
    expect(screen.queryAllByRole("button")).toHaveLength(0);
  });

  it("data-access::manage may change a rule, not add or delete one", () => {
    renderAs(["data-access::manage"]);
    expect(buttons()).toEqual([expect.stringMatching(/^Edit/)]);
  });

  it("data-gateway::edit may change, add and delete", () => {
    renderAs(["data-gateway::edit"]);
    expect(buttons()).toEqual([
      expect.stringMatching(/^Edit/),
      expect.stringMatching(/^Delete/),
      expect.stringMatching(/Add/),
    ]);
  });
});
