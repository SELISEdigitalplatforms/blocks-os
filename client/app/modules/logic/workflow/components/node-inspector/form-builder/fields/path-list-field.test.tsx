import { describe, expect, it } from "vitest";
import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { FieldSchema } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { PathListField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/path-list-field";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };
const field: FieldSchema = { id: "fields", key: "fields", type: "path-list" };

describe("PathListField", () => {
  it("lists the paths sorted by name, nested ones under their parent", () => {
    renderWithProviders(
      <PathListField
        field={field}
        value={["user.name", "id", "items[].sku", "user.address.city", "Amount"]}
        onChange={() => {}}
        data={{}}
        config={cfg}
      />,
    );

    const rows = screen.getAllByRole("listitem").map((row) => row.textContent);
    expect(rows).toEqual(["Amount", "id", "items[].sku", "user.address.city", "user.name"]);
  });
});
