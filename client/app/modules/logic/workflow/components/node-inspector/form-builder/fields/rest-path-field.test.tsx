import React from "react";
import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { FormBuilder } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-builder";
import { NodeSchemaActionDataActionV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-dataAction-v1";
import type {
  FieldSchema,
  SelectOption,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { FIELD_COMPONENTS_REGISTRY } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/fields";
import { RestPathField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/rest-path-field";
import schemasEn from "@/modules/logic/i18n/logic.workflow.nodes.schemas.en.json";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };

const entities = (): Promise<SelectOption[]> =>
  Promise.resolve([
    { value: "Orders", label: "Orders" },
    { value: "Users", label: "Users" },
  ]);

const pathField = (extra: Partial<FieldSchema> = {}): FieldSchema => ({
  id: "restPath",
  key: "restPath",
  type: "rest-path",
  label: "Path",
  placeholder: "/EntityName",
  ...extra,
});

const renderField = ({
  value = "",
  data = {},
  onChange = vi.fn(),
  field = pathField(),
  readOnly = false,
}: {
  value?: string;
  data?: Record<string, unknown>;
  onChange?: (value: unknown) => void;
  field?: FieldSchema;
  readOnly?: boolean;
} = {}) => {
  const view = renderWithProviders(
    <RestPathField
      field={field}
      value={value}
      onChange={onChange}
      data={data}
      config={cfg}
      readOnly={readOnly}
    />,
  );
  return { ...view, input: screen.getByRole("combobox") as HTMLInputElement, onChange };
};

const suggestionValues = (container: HTMLElement) =>
  Array.from(container.querySelectorAll("datalist option")).map((option) =>
    option.getAttribute("value"),
  );

const paste = (input: HTMLInputElement, text: string) =>
  fireEvent.paste(input, { clipboardData: { getData: () => text } });

describe("RestPathField suggestions (H4)", () => {
  it("offers one path per entity, then the entity's routes once the first segment names it", async () => {
    const options = vi.fn(entities);
    const { container, input, rerender } = renderField({ field: pathField({ options }) });

    await waitFor(() => expect(suggestionValues(container)).toEqual(["/Orders", "/Users"]));
    expect(input.getAttribute("list")).toBe(container.querySelector("datalist")?.id);

    rerender(
      <RestPathField
        field={pathField({ options })}
        value="/Orders"
        onChange={vi.fn()}
        data={{}}
        config={cfg}
      />,
    );
    expect(suggestionValues(container)).toEqual([
      "/Orders",
      "/Users",
      "/Orders/{itemId}",
      "/Orders:query",
      "/Orders:insertMany",
      "/Orders:updateMany",
      "/Orders:deleteMany",
    ]);
    // §5 budget 3: one load per mount, whatever is typed.
    expect(options).toHaveBeenCalledTimes(1);
  });

  it("shows no suggestions and no error while the names fail to load", async () => {
    const options = vi.fn(() => Promise.reject(new Error("down")));
    const { container } = renderField({ field: pathField({ options }) });

    await waitFor(() => expect(options).toHaveBeenCalled());
    expect(suggestionValues(container)).toEqual([]);
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("works without an options loader", () => {
    const { container } = renderField();
    expect(suggestionValues(container)).toEqual([]);
  });
});

describe("RestPathField typing and paste (H5)", () => {
  it("writes the typed path as a patch of its own key", () => {
    const { input, onChange } = renderField();
    fireEvent.change(input, { target: { value: "/Orders" } });
    expect(onChange).toHaveBeenCalledWith({ restPath: "/Orders" });
  });

  it("Example 8: a pasted request line fills the path and merges its parameters in one change", () => {
    const { input, onChange } = renderField({
      data: { restQueryParams: { pageSize: "10", order: "Title:ASC" } },
    });

    paste(input, "/Orders?pageNo=2&pageSize=50&select=Title,Qty");

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith({
      restPath: "/Orders",
      restQueryParams: { pageSize: "50", order: "Title:ASC", pageNo: "2", select: "Title,Qty" },
    });
  });

  it("splits the whole value with the paste in place of the selection", () => {
    const { input, onChange } = renderField({ value: "/Old" });
    input.setSelectionRange(1, 4);

    paste(input, "Orders?a=1");

    expect(onChange).toHaveBeenCalledWith({ restPath: "/Orders", restQueryParams: { a: "1" } });
  });

  it("leaves a paste without ? to the input", () => {
    const { input, onChange } = renderField();
    paste(input, "/Orders");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("does not split a ? typed earlier when the pasted text has none", () => {
    const { input, onChange } = renderField({ value: "/Orders?x" });
    input.setSelectionRange(9, 9);

    paste(input, "1");

    expect(onChange).not.toHaveBeenCalled();
  });

  it("does not split a typed ?, which shows its error instead", () => {
    const { input, onChange, rerender } = renderField();
    fireEvent.change(input, { target: { value: "/Orders?pageNo=1" } });
    expect(onChange).toHaveBeenCalledWith({ restPath: "/Orders?pageNo=1" });

    rerender(
      <RestPathField
        field={pathField()}
        value="/Orders?pageNo=1"
        onChange={onChange}
        data={{}}
        config={cfg}
      />,
    );
    expect(screen.getByRole("alert").textContent).toBe(
      "The path can't contain ? or #. Put query parameters in Query Parameters.",
    );
  });
});

describe("RestPathField check (C2)", () => {
  it.each([
    ["Orders", "The path doesn't start with /. Start it with / and the entity name."],
    ["/a\\b", "The path has a backslash. Use / between segments."],
    [
      "/a b",
      "The path has a space or control character. Remove it, or encode it (a space is %20).",
    ],
    ["/a#b", "The path can't contain ? or #. Put query parameters in Query Parameters."],
    ["//evil.example/x", "The path has an empty segment (//). Remove the extra slash."],
    ["/Orders/../x", "The path has a . or .. segment. Remove it."],
    [
      "/E/%zz",
      "The path has a % that doesn't start a valid escape. Fix it, or encode the % as %25.",
    ],
    [
      "/http:/x",
      "The path looks like a full URL. Enter only the part after the gateway address, such as /EntityName.",
    ],
    ["/Orders/{itemId}", "Replace {itemId} with a record id."],
  ])("%s shows its message in an alert tied to the input", (value, message) => {
    const { input } = renderField({ value });

    const alert = screen.getByRole("alert");
    expect(alert.textContent).toBe(message);
    expect(input.getAttribute("aria-invalid")).toBe("true");
    expect(input.getAttribute("aria-describedby")).toBe(alert.id);
  });

  it("has English text for escapes-base, which the console's own gateway base never produces", () => {
    expect(schemasEn["NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_ESCAPES_BASE"]).toBe(
      "The path leads outside the gateway. Remove any encoded . or .. segments.",
    );
  });

  it.each(["", "/Orders", "/Orders/{{ $json.id }}", "/Orders:deleteMany"])(
    "%s shows no error",
    (value) => {
      const { input } = renderField({ value });
      expect(screen.queryByRole("alert")).toBeNull();
      expect(input.getAttribute("aria-invalid")).toBe("false");
      expect(input.getAttribute("aria-describedby")).toBeNull();
    },
  );

  it("read-only still shows the error and ignores a paste", () => {
    const { input, onChange } = renderField({ value: "/Orders/../x", readOnly: true });
    expect(screen.getByRole("alert")).toBeTruthy();
    paste(input, "/Orders?pageNo=1");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("a disabled (executed) field ignores a paste", () => {
    const { input, onChange } = renderField({ field: pathField({ disabled: true }) });
    paste(input, "/Orders?pageNo=1");
    expect(onChange).not.toHaveBeenCalled();
  });
});

describe("rest-path in the form builder", () => {
  it("is registered", () => {
    expect(FIELD_COMPONENTS_REGISTRY["rest-path"]).toBe(RestPathField);
  });

  const Harness = ({ onChangeSpy }: { onChangeSpy: (data: Record<string, unknown>) => void }) => {
    const [data, setData] = React.useState<Record<string, unknown>>({
      restPath: "",
      restQueryParams: { pageSize: "10" },
      other: 1,
    });
    return (
      <FormBuilder
        fields={[pathField()]}
        data={data}
        onChange={(next) => {
          onChangeSpy(next);
          setData(next);
        }}
      />
    );
  };

  it("goes through the patch path: a paste writes the path and the parameters together", () => {
    const spy = vi.fn();
    renderWithProviders(<Harness onChangeSpy={spy} />);

    paste(screen.getByRole("combobox") as HTMLInputElement, "/Orders?pageNo=2");

    expect(spy).toHaveBeenCalledTimes(1);
    expect(spy).toHaveBeenCalledWith({
      restPath: "/Orders",
      restQueryParams: { pageSize: "10", pageNo: "2" },
      other: 1,
    });
  });

  it("a keystroke writes only the path", () => {
    const spy = vi.fn();
    renderWithProviders(<Harness onChangeSpy={spy} />);

    fireEvent.change(screen.getByRole("combobox"), { target: { value: "/O" } });

    expect(spy).toHaveBeenCalledWith({
      restPath: "/O",
      restQueryParams: { pageSize: "10" },
      other: 1,
    });
  });
});

describe("Data Action mode select in the form builder (H2, H12, C1)", () => {
  const modeField = () =>
    NodeSchemaActionDataActionV1.schema.parameters.find(
      (f) => f.key === "dataMode",
    )! as FieldSchema;
  const methodField = () =>
    NodeSchemaActionDataActionV1.schema.parameters.find(
      (f) => f.key === "restMethod",
    )! as FieldSchema;

  const ModeHarness = ({
    initial,
    onChangeSpy,
  }: {
    initial: Record<string, unknown>;
    onChangeSpy: (data: Record<string, unknown>) => void;
  }) => {
    const [data, setData] = React.useState<Record<string, unknown>>(initial);
    return (
      <FormBuilder
        fields={[modeField(), methodField()]}
        data={data}
        onChange={(next) => {
          onChangeSpy(next);
          setData(next);
        }}
      />
    );
  };

  const openModeList = async () => {
    const trigger = document.getElementById("dataMode") as HTMLElement;
    await waitFor(() => expect(trigger.hasAttribute("disabled")).toBe(false));
    await act(async () => {
      fireEvent.pointerDown(trigger, { button: 0, ctrlKey: false, pointerType: "mouse" });
    });
    return () => screen.getAllByRole("option").map((option) => option.textContent);
  };

  it("opens a saved Guided node as Guided with three options and writes nothing", async () => {
    const spy = vi.fn();
    renderWithProviders(
      <ModeHarness initial={{ rawQueryMode: false, actionType: "deleteData" }} onChangeSpy={spy} />,
    );

    const options = await openModeList();
    await waitFor(() =>
      expect(options()).toEqual(["Raw Query (GraphQL)", "REST API", "Guided (legacy)"]),
    );
    expect(spy).not.toHaveBeenCalled();
  });

  it("choosing REST API stores requestMode and rawQueryMode only, then drops Guided", async () => {
    const spy = vi.fn();
    renderWithProviders(
      <ModeHarness initial={{ rawQueryMode: false, actionType: "deleteData" }} onChangeSpy={spy} />,
    );

    await openModeList();
    fireEvent.click(await screen.findByRole("option", { name: "REST API" }));

    expect(spy).toHaveBeenCalledWith({
      rawQueryMode: true,
      actionType: "deleteData",
      requestMode: "rest",
    });
    expect("dataMode" in spy.mock.calls[0][0]).toBe(false);

    const options = await openModeList();
    await waitFor(() => expect(options()).toEqual(["Raw Query (GraphQL)", "REST API"]));
  });

  it("shows GET for a node saved before REST mode, without writing it", async () => {
    const spy = vi.fn();
    renderWithProviders(
      <ModeHarness initial={{ requestMode: "rest", rawQueryMode: true }} onChangeSpy={spy} />,
    );

    await waitFor(() =>
      expect(document.getElementById("restMethod")?.textContent).toContain("GET"),
    );
    expect(spy).not.toHaveBeenCalled();
  });
});
