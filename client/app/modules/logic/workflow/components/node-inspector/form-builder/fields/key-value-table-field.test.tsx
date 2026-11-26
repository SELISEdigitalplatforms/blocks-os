import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { FieldSchema } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { KeyValueTableField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/key-value-table-field";
import { FIELD_COMPONENTS_REGISTRY } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/fields";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };

const field = (extra: Partial<FieldSchema> = {}): FieldSchema => ({
  id: "q",
  key: "q",
  label: "Query Parameters",
  type: "key-value-table",
  keyLabel: "Name",
  valueLabel: "Value",
  ...extra,
});

describe("KeyValueTableField", () => {
  it("is registered as key-value-table", () => {
    expect(FIELD_COMPONENTS_REGISTRY["key-value-table"]).toBe(KeyValueTableField);
  });

  it("shows a header and one row per pair, and saves edits", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyValueTableField field={field()} value={{ pageNo: "2", pageSize: "20" }} onChange={onChange} config={cfg} />,
    );

    expect(screen.getByText("Name")).toBeTruthy();
    expect(screen.getByDisplayValue("pageNo")).toBeTruthy();

    fireEvent.change(screen.getByDisplayValue("20"), { target: { value: "50" } });
    expect(onChange).toHaveBeenLastCalledWith({ pageNo: "2", pageSize: "50" });
  });

  it("removes a row with its cross", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyValueTableField field={field()} value={{ pageNo: "2", pageSize: "20" }} onChange={onChange} config={cfg} />,
    );

    fireEvent.click(screen.getByRole("button", { name: "Remove row 1" }));
    expect(onChange).toHaveBeenLastCalledWith({ pageSize: "20" });
    expect(screen.queryByDisplayValue("pageNo")).toBeNull();
  });

  it("adds an empty row from the empty state", () => {
    renderWithProviders(<KeyValueTableField field={field()} value={{}} onChange={vi.fn()} config={cfg} />);

    expect(screen.getByText("No entries yet")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /Add Field/ }));
    expect(screen.getByLabelText("Name 1")).toBeTruthy();
  });

  it("shows locked rows read-only, without a cross, and never saves them", async () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyValueTableField
        field={field({ locked: async () => ({ api_key: "abc" }), lockedDependencies: ["routePath"] })}
        value={{ page: "2" }}
        onChange={onChange}
        data={{ routePath: "a" }}
        config={cfg}
      />,
    );

    const lockedKey = (await screen.findByDisplayValue("api_key")) as HTMLInputElement;
    expect(lockedKey.disabled).toBe(true);
    expect((screen.getByDisplayValue("abc") as HTMLInputElement).disabled).toBe(true);
    // Only the user's own row can be removed.
    expect(screen.getAllByRole("button", { name: /Remove row/ })).toHaveLength(1);

    fireEvent.change(screen.getByDisplayValue("2"), { target: { value: "3" } });
    expect(onChange).toHaveBeenLastCalledWith({ page: "3" });
  });

  it("hides the cross and Add Field when read-only", () => {
    renderWithProviders(
      <KeyValueTableField field={field()} value={{ pageNo: "2" }} onChange={vi.fn()} readOnly config={cfg} />,
    );

    expect(screen.queryByRole("button", { name: /Remove row/ })).toBeNull();
    expect(screen.queryByRole("button", { name: /Add Field/ })).toBeNull();
  });
});
