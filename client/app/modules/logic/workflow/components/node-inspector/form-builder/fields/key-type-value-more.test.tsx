import React from "react";
import { fireEvent, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { KeyTypeValueField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/key-type-value-field";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const field = (extra: Record<string, unknown> = {}): any => ({
  id: "ktv",
  key: "fields",
  type: "key-type-value-pairs",
  ...extra,
});

afterEach(() => {
  document.body.style.pointerEvents = "";
});

describe("KeyTypeValueField", () => {
  it("renders the empty add prompt and adds a pair", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    fireEvent.click(screen.getByText("Add Field"));
    expect(onChange).toHaveBeenCalledWith([]);
  });

  it("removes a pair", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[{ key: "k", type: "string", value: "v" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    const buttons = screen.getAllByRole("button");
    fireEvent.click(buttons[0]);
    expect(onChange).toHaveBeenCalledWith([]);
  });

  it("switches a pair to the array type and edits chips", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[{ key: "tags", type: "string", value: "" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    // open the type Select and pick Array
    await user.click(screen.getByRole("combobox"));
    await user.click(await screen.findByText("Array"));
    expect(onChange).toHaveBeenCalledWith([
      expect.objectContaining({ type: "array", value: [] }),
    ]);
    // the chips input renders for array types
    const chipInput = screen.getByPlaceholderText("Type and press enter");
    fireEvent.change(chipInput, { target: { value: "one" } });
    fireEvent.keyDown(chipInput, { key: "Enter" });
    expect(onChange).toHaveBeenCalledWith([
      expect.objectContaining({ value: ["one"] }),
    ]);
  });

  it("edits a non-array value through the expression input", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[{ key: "k", type: "string", value: "" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    const inputs = document.querySelectorAll("input");
    // the value expression input is the last input
    fireEvent.change(inputs[inputs.length - 1], { target: { value: "hi" } });
    expect(onChange).toHaveBeenCalledWith([
      expect.objectContaining({ value: "hi" }),
    ]);
  });

  it("H14: without options offers the five Set Field types and adds string rows", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[{ key: "k", type: "string", value: "" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    await user.click(screen.getByRole("combobox"));
    const options = await screen.findAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual([
      "String",
      "Number",
      "Array",
      "Boolean",
      "Date & Time",
    ]);
  });

  it("H14: the Set Field add button still adds a string row", () => {
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field()}
        value={[{ key: "k", type: "string", value: "v" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    fireEvent.click(screen.getByText("Add Field"));
    const inputs = document.querySelectorAll("input");
    fireEvent.change(inputs[inputs.length - 2], { target: { value: "k2" } });
    expect(onChange).toHaveBeenLastCalledWith([
      { key: "k", type: "string", value: "v" },
      { key: "k2", type: "string", value: "" },
    ]);
  });

  const multipartOptions = [
    { label: "Text", value: "text" },
    { label: "File", value: "file", description: "Storage file ID hint" },
  ];

  it("takes its row types from field.options, adding rows of the first type", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field({ options: multipartOptions })}
        value={[{ key: "doc", type: "text", value: "" }]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    await user.click(screen.getByRole("combobox"));
    const options = await screen.findAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual(["Text", "File"]);
    await user.click(screen.getByRole("option", { name: "File" }));
    expect(onChange).toHaveBeenLastCalledWith([{ key: "doc", type: "file", value: "" }]);

    await user.click(screen.getByText("Add Field"));
    const inputs = document.querySelectorAll("input");
    fireEvent.change(inputs[inputs.length - 2], { target: { value: "title" } });
    expect(onChange).toHaveBeenLastCalledWith([
      { key: "doc", type: "file", value: "" },
      { key: "title", type: "text", value: "" },
    ]);
  });

  it("shows the option's description as the hint of a row of that type", () => {
    renderWithProviders(
      <KeyTypeValueField
        field={field({ options: multipartOptions })}
        value={[
          { key: "title", type: "text", value: "" },
          { key: "doc", type: "file", value: "" },
        ]}
        onChange={vi.fn()}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    expect(screen.getAllByPlaceholderText("Storage file ID hint")).toHaveLength(1);
    expect(screen.getAllByPlaceholderText("Value")).toHaveLength(1);
  });

  it("falls back to the Set Field types when options is empty or loaded asynchronously", () => {
    renderWithProviders(
      <KeyTypeValueField
        field={field({ options: [] })}
        value={[]}
        onChange={vi.fn()}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    const onChange = vi.fn();
    renderWithProviders(
      <KeyTypeValueField
        field={field({ options: () => Promise.resolve(multipartOptions) })}
        value={[]}
        onChange={onChange}
        data={{}}
        config={cfg}
        readOnly={false}
      />,
    );
    fireEvent.click(screen.getAllByText("Add Field")[1]);
    const inputs = document.querySelectorAll("input");
    fireEvent.change(inputs[inputs.length - 2], { target: { value: "k" } });
    expect(onChange).toHaveBeenLastCalledWith([{ key: "k", type: "string", value: "" }]);
  });
});
