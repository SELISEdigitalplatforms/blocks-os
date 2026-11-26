import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ImportReviewRow } from "@/modules/data/data-gateway/components/import-schema/import-review-row";
import { previewRow } from "@/modules/data/data-gateway/components/import-schema/fixtures";
import type { ISchemaImportPreviewRow } from "@/modules/data/data-gateway/models/schema-import-export-notification";

const renderRow = (
  row: ISchemaImportPreviewRow,
  props: Partial<Parameters<typeof ImportReviewRow>[0]> = {},
) => {
  const onCheckedChange = vi.fn();
  const onExpandedChange = vi.fn();
  const view = render(
    <ul>
      <ImportReviewRow
        row={row}
        checked
        expanded={false}
        onCheckedChange={onCheckedChange}
        onExpandedChange={onExpandedChange}
        {...props}
      />
    </ul>,
  );
  return { ...view, onCheckedChange, onExpandedChange };
};

describe("ImportReviewRow", () => {
  it("reports a tick by click and by Space on its checkbox (C13)", async () => {
    const user = userEvent.setup();
    const { onCheckedChange } = renderRow(previewRow({ schemaName: "Customer" }));
    await user.click(screen.getByRole("checkbox", { name: "Customer" }));
    expect(onCheckedChange).toHaveBeenLastCalledWith(false);
    screen.getByRole("checkbox", { name: "Customer" }).focus();
    await user.keyboard(" ");
    expect(onCheckedChange).toHaveBeenCalledTimes(2);
  });

  it("disables a blocked row's checkbox and shows its reason (C1)", () => {
    renderRow(
      previewRow({ schemaName: "Old", status: "blocked", reasonCode: "reservedCollectionName" }),
      { checked: false },
    );
    expect(screen.getByRole("checkbox", { name: "Old" })).toBeDisabled();
    expect(screen.getByText("Its collection name is reserved.")).toBeInTheDocument();
  });

  it("shows a generic reason for an unknown code", () => {
    renderRow(previewRow({ schemaName: "Old", status: "blocked", reasonCode: "somethingNew" }), {
      checked: false,
    });
    expect(screen.getByText("This schema cannot be imported.")).toBeInTheDocument();
  });

  it("asks to expand a Changed row and shows its changes when expanded (H3)", async () => {
    const user = userEvent.setup();
    const changed = previewRow({
      schemaName: "Order",
      status: "changed",
      changes: [
        {
          field: "validation:email:Regex",
          label: "",
          kind: "removed",
          mine: "^a$",
          incoming: null,
        },
      ],
    });
    const { onExpandedChange, rerender } = renderRow(changed);
    expect(screen.queryByTestId("import-review-change")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Show changes for Order" }));
    expect(onExpandedChange).toHaveBeenCalledWith(true);

    rerender(
      <ul>
        <ImportReviewRow
          row={changed}
          checked
          expanded
          onCheckedChange={vi.fn()}
          onExpandedChange={vi.fn()}
        />
      </ul>,
    );
    const group = screen.getByTestId("import-review-group-validations");
    expect(within(group).getByText("Validation rules")).toBeInTheDocument();
    expect(within(group).getByText("Rule Regex on email")).toBeInTheDocument();
    expect(within(group).getByText("Removed")).toBeInTheDocument();
    expect(within(group).getByText("^a$")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Hide changes for Order" })).toHaveAttribute(
      "aria-expanded",
      "true",
    );
  });

  it("shows not set for a removed change without a current value", () => {
    renderRow(
      previewRow({
        schemaName: "Order",
        status: "changed",
        changes: [{ field: "index:i_1", label: "", kind: "removed", mine: null, incoming: null }],
      }),
      { expanded: true },
    );
    expect(screen.getByText("not set")).toBeInTheDocument();
  });
});
