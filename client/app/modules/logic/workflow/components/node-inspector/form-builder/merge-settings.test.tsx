import { fireEvent, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { FormBuilder } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-builder";
import { NodeSchemasDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schemas";

describe("Merge settings through the form builder", () => {
  const schema = NodeSchemasDefinition.transformmergev2.schema;
  const saved = { mode: "append", numberInputs: 2, runWhen: "all" };

  it("saves Number of Inputs as a number only when the field is left, kept within 2 to 10", () => {
    const onChange = vi.fn();
    renderWithProviders(<FormBuilder fields={schema.parameters} data={saved} onChange={onChange} />);

    const numberInputs = screen.getByRole("spinbutton") as HTMLInputElement;
    expect(numberInputs.value).toBe("2");
    fireEvent.change(numberInputs, { target: { value: "1" } });
    fireEvent.change(numberInputs, { target: { value: "12" } });
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.blur(numberInputs);
    expect(onChange).toHaveBeenLastCalledWith({ ...saved, numberInputs: 10 });
  });

  it("shows Run When and saves the chosen option", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(<FormBuilder fields={schema.parameters} data={saved} onChange={onChange} />);

    const [, runWhen] = screen.getAllByRole("combobox");
    expect(runWhen.textContent).toBe("All");
    await user.click(runWhen);
    expect(await screen.findByText("Output the data from every input that has some. Empty inputs are skipped.")).toBeTruthy();
    await user.click(screen.getByRole("option", { name: /^Any/ }));

    expect(onChange).toHaveBeenLastCalledWith({ ...saved, runWhen: "any" });
  });

  describe("Combine by Position", () => {
    const combine = { mode: "combineByPosition", numberInputs: 2, runWhen: "all" };

    it("shows Clash Handling and Include Any Unpaired Items, and nothing nested until Clash Handling is on", () => {
      renderWithProviders(<FormBuilder fields={schema.parameters} data={combine} onChange={vi.fn()} />);

      expect(screen.getByText("Clash Handling")).toBeTruthy();
      expect(screen.getByText("Include Any Unpaired Items")).toBeTruthy();
      expect(screen.queryByText("When Field Values Clash")).toBeNull();
      expect(screen.queryByText("Merging Nested Fields")).toBeNull();
      expect(screen.queryByText("Minimize Empty Fields")).toBeNull();
    });

    it("turning Clash Handling on saves n8n's collection with input numbers", async () => {
      const user = userEvent.setup();
      const onChange = vi.fn();
      renderWithProviders(<FormBuilder fields={schema.parameters} data={combine} onChange={onChange} />);

      const [clashHandling] = screen.getAllByRole("switch");
      await user.click(clashHandling);

      expect(onChange).toHaveBeenLastCalledWith({ ...combine, options: { clashHandling: { values: { resolveClash: "addSuffix" } } } });
    });

    it("Include Any Unpaired Items saves under options", async () => {
      const user = userEvent.setup();
      const onChange = vi.fn();
      renderWithProviders(<FormBuilder fields={schema.parameters} data={combine} onChange={onChange} />);

      const [, includeUnpaired] = screen.getAllByRole("switch");
      await user.click(includeUnpaired);

      expect(onChange).toHaveBeenLastCalledWith({ ...combine, options: { includeUnpaired: true } });
    });

    it("with input numbers, the nested-field settings stay hidden; with a preferred input they show", () => {
      const { unmount } = renderWithProviders(
        <FormBuilder fields={schema.parameters} data={{ ...combine, options: { clashHandling: { values: { resolveClash: "addSuffix" } } } }} onChange={vi.fn()} />,
      );
      expect(screen.getByText("When Field Values Clash")).toBeTruthy();
      expect(screen.getAllByRole("switch")[0].getAttribute("aria-checked")).toBe("true");
      expect(screen.queryByText("Merging Nested Fields")).toBeNull();
      unmount();

      renderWithProviders(
        <FormBuilder fields={schema.parameters} data={{ ...combine, options: { clashHandling: { values: { resolveClash: "preferInput1" } } } }} onChange={vi.fn()} />,
      );
      expect(screen.getByText("Merging Nested Fields")).toBeTruthy();
      expect(screen.getByText("Minimize Empty Fields")).toBeTruthy();
    });
  });
});
