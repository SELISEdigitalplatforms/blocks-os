import { fireEvent, render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { RecordFieldInput } from "@/modules/data/data-gateway/components/schema-data/record-field-input";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";

type SchemaEntry = { uri: string; fileMatch?: string[]; schema?: unknown };
type Options = { schemas?: SchemaEntry[]; [flag: string]: unknown };

const fake = vi.hoisted(() => {
  const json = { diagnosticsOptions: {} as Options, setDiagnosticsOptions: vi.fn() };
  json.setDiagnosticsOptions.mockImplementation((options: Options) => {
    json.diagnosticsOptions = options;
  });
  return { json, monaco: { languages: { json: { jsonDefaults: json } } } };
});

vi.mock("@/modules/data/data-gateway/components/playground/monaco-editor", async () => {
  const { useEffect } = await import("react");
  function MockEditor({
    path,
    value,
    onChange,
    onMount,
    options,
  }: {
    path?: string;
    value?: string;
    onChange?: (value: string | undefined) => void;
    onMount?: (editor: unknown, monaco: unknown) => void;
    options?: { readOnly?: boolean };
  }) {
    useEffect(() => {
      onMount?.({}, fake.monaco);
      // Mount once, like Monaco.
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, []);
    return (
      <textarea
        aria-label="JSON editor"
        data-path={path}
        value={value}
        readOnly={options?.readOnly}
        onChange={(event) => onChange?.(event.target.value === "" ? undefined : event.target.value)}
      />
    );
  }
  return { PlaygroundMonacoEditor: MockEditor, usePlaygroundMonacoTheme: () => "light" };
});

const field = (name: string, type: string, extra: Partial<ShapeField> = {}): ShapeField => ({
  name,
  type,
  isArray: false,
  isBase: false,
  ...extra,
});

type Props = Parameters<typeof RecordFieldInput>[0];

const renderInput = (props: Partial<Props> & Pick<Props, "field">) =>
  render(
    <RecordFieldInput
      id="f1"
      value=""
      onChange={vi.fn()}
      readOnly={false}
      isPii={false}
      {...props}
    />,
  );

beforeEach(() => {
  fake.json.setDiagnosticsOptions.mockClear();
  fake.json.diagnosticsOptions = {};
});

describe("RecordFieldInput", () => {
  it("labels the input with the field name and its published type", () => {
    renderInput({ field: field("Count", "Int"), value: "3" });
    const label = document.getElementById("f1-label")!;
    expect(label).toHaveTextContent("Count");
    expect(label).toHaveTextContent("Int");
    const input = screen.getByLabelText(/Count/);
    expect(input).toHaveAttribute("inputMode", "numeric");
    expect(input).toHaveValue("3");
  });

  it("shows an array type with [] and edits it in the JSON editor", () => {
    renderInput({ field: field("Labels", "String", { isArray: true }), value: '["a"]' });
    expect(document.getElementById("f1-label")).toHaveTextContent("String[]");
    expect(screen.getByRole("group", { name: /Labels/ })).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "JSON editor" })).toHaveValue('["a"]');
  });

  it("H16: labels a DateTime input UTC and uses a datetime-local input with seconds", () => {
    renderInput({ field: field("DueDate", "DateTime"), value: "2026-03-04T05:06:07" });
    expect(document.getElementById("f1-label")).toHaveTextContent("UTC");
    const input = screen.getByLabelText(/DueDate/);
    expect(input).toHaveAttribute("type", "datetime-local");
    expect(input).toHaveAttribute("step", "1");
  });

  it("C18: links the error by aria-describedby and marks the input invalid", () => {
    renderInput({ field: field("Title", "String"), error: "Title must be unique" });
    const input = screen.getByLabelText(/Title/);
    expect(input).toHaveAttribute("aria-invalid", "true");
    const errorId = input.getAttribute("aria-describedby")!;
    expect(document.getElementById(errorId)).toHaveTextContent("Title must be unique");
    expect(input).toHaveAccessibleDescription("Title must be unique");
  });

  it("has no aria-invalid or description without an error", () => {
    renderInput({ field: field("Title", "String") });
    const input = screen.getByLabelText(/Title/);
    expect(input).not.toHaveAttribute("aria-invalid");
    expect(input).not.toHaveAttribute("aria-describedby");
  });

  it("propagates readOnly to text inputs, switches, selects and the JSON editor", () => {
    const { unmount } = renderInput({ field: field("Title", "String"), readOnly: true });
    expect(screen.getByLabelText(/Title/)).toHaveAttribute("readonly");
    unmount();

    const sw = renderInput({ field: field("Active", "Boolean"), value: true, readOnly: true });
    expect(screen.getByRole("switch")).toBeDisabled();
    sw.unmount();

    const sel = renderInput({
      field: field("Status", "Enum", { enumValues: ["Open"] }),
      value: "Open",
      readOnly: true,
    });
    expect(screen.getByRole("combobox")).toBeDisabled();
    sel.unmount();

    renderInput({ field: field("Address", "AddressInput"), value: "{}", readOnly: true });
    expect(screen.getByRole("textbox", { name: "JSON editor" })).toHaveAttribute("readonly");
  });

  it("C10: a PII field is an empty password input with the hidden-value placeholder", () => {
    const onChange = vi.fn();
    renderInput({ field: field("Secret", "String"), isPii: true, onChange });
    const input = screen.getByLabelText(/Secret/);
    expect(input).toHaveAttribute("type", "password");
    expect(input).toHaveAttribute("autocomplete", "off");
    expect(input).toHaveAttribute("placeholder", "Hidden. Type a new value to replace it.");
    expect(input).toHaveValue("");
    fireEvent.change(input, { target: { value: "new" } });
    expect(onChange).toHaveBeenCalledWith("new");
  });

  it("a Float input uses the decimal keyboard and reports changes", () => {
    const onChange = vi.fn();
    renderInput({ field: field("Price", "Float"), value: "1.5", onChange });
    const input = screen.getByLabelText(/Price/);
    expect(input).toHaveAttribute("inputMode", "decimal");
    fireEvent.change(input, { target: { value: "2.5" } });
    expect(onChange).toHaveBeenCalledWith("2.5");
  });

  it("a Boolean switch reports the new value", () => {
    const onChange = vi.fn();
    renderInput({ field: field("Active", "Boolean"), value: false, onChange });
    fireEvent.click(screen.getByRole("switch"));
    expect(onChange).toHaveBeenCalledWith(true);
  });

  it("registers the JSON field's schema for its own model only, keeps other schemas, and removes it on unmount", () => {
    const other: SchemaEntry = {
      uri: "inmemory://other.schema.json",
      fileMatch: ["other.json"],
      schema: {},
    };
    fake.json.diagnosticsOptions = { allowComments: true, schemas: [other] };
    const onChange = vi.fn();
    const { unmount } = renderInput({
      field: field("Address", "AddressInput", { children: [field("Street", "String")] }),
      value: "{}",
      onChange,
      error: "Enter valid JSON.",
    });
    const editor = screen.getByRole("textbox", { name: "JSON editor" });
    const modelUri = editor.dataset.path!;
    const schemas = fake.json.diagnosticsOptions.schemas ?? [];
    expect(fake.json.diagnosticsOptions).toMatchObject({ allowComments: true, validate: true });
    expect(schemas[0]).toBe(other);
    expect(schemas[1].fileMatch).toEqual([modelUri]);
    expect(JSON.stringify(schemas[1].schema)).toContain("Street");

    const group = screen.getByRole("group", { name: /Address/ });
    expect(group).toHaveAttribute("aria-invalid", "true");
    expect(group).toHaveAttribute("aria-describedby", "f1-example f1-error");

    fireEvent.change(editor, { target: { value: '{"Street":"x"}' } });
    expect(onChange).toHaveBeenLastCalledWith('{"Street":"x"}');
    fireEvent.change(editor, { target: { value: "" } });
    expect(onChange).toHaveBeenLastCalledWith("");

    unmount();
    expect(fake.json.diagnosticsOptions.schemas).toEqual([other]);
  });

  it("gives each JSON editor its own model path", () => {
    render(
      <>
        <RecordFieldInput
          id="a"
          field={field("A", "GeoJson")}
          value=""
          onChange={vi.fn()}
          readOnly={false}
          isPii={false}
        />
        <RecordFieldInput
          id="b"
          field={field("B", "GeoJson")}
          value=""
          onChange={vi.fn()}
          readOnly={false}
          isPii={false}
        />
      </>,
    );
    const [first, second] = screen.getAllByRole("textbox", { name: "JSON editor" });
    expect(first.dataset.path).not.toBe(second.dataset.path);
  });
});
