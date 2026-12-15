import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it, vi } from "vitest";
import { ChipsInput, ChipsInputList, ChipsInputField, useChipsContext } from "./chips-input";

const Harness = ({
  initial = [],
  validatorRegex,
  customValidator,
  errorMessage,
}: {
  initial?: string[];
  validatorRegex?: RegExp;
  customValidator?: (v: string) => boolean;
  errorMessage?: string;
}) => {
  const [value, setValue] = useState<string[]>(initial);
  return (
    <ChipsInput
      value={value}
      onChange={setValue}
      validatorRegex={validatorRegex}
      customValidator={customValidator}
      validatorRegexErrorMessage={errorMessage}
    >
      <ChipsInputList />
      <ChipsInputField />
    </ChipsInput>
  );
};

describe("ChipsInput", () => {
  it("adds a chip on Enter and clears the input", async () => {
    const user = userEvent.setup();
    render(<Harness />);
    const input = screen.getByPlaceholderText("Type and press enter");
    await user.type(input, "apple{Enter}");
    expect(screen.getByText("apple")).toBeTruthy();
    expect((input as HTMLInputElement).value).toBe("");
  });

  it("renders existing chips and removes one when its X is clicked", async () => {
    const user = userEvent.setup();
    render(<Harness initial={["one", "two"]} />);
    expect(screen.getByText("one")).toBeTruthy();
    await user.click(screen.getByLabelText("Remove one"));
    expect(screen.queryByText("one")).toBeNull();
    expect(screen.getByText("two")).toBeTruthy();
  });

  it("removes a chip from the keyboard with its non-submitting X button", async () => {
    const user = userEvent.setup();
    render(<Harness initial={["one", "two"]} />);
    const remove = screen.getByRole("button", { name: "Remove one" });
    expect(remove.getAttribute("type")).toBe("button");
    remove.focus();
    await user.keyboard("{Enter}");
    expect(screen.queryByText("one")).toBeNull();
    expect(screen.getByText("two")).toBeTruthy();
  });

  it("does not add a chip when the input is only whitespace", async () => {
    const user = userEvent.setup();
    render(<Harness />);
    const input = screen.getByPlaceholderText("Type and press enter");
    await user.type(input, "   {Enter}");
    expect(screen.queryByText("   ")).toBeNull();
  });

  it("shows a regex validation error and blocks adding", async () => {
    const user = userEvent.setup();
    render(<Harness validatorRegex={/^\d+$/} errorMessage="Numbers only" />);
    const input = screen.getByPlaceholderText("Type and press enter");
    await user.type(input, "abc");
    expect(screen.getByText("Numbers only")).toBeTruthy();
    await user.type(input, "{Enter}");
    // still invalid, so no chip is added
    expect(screen.queryByText("abc")).toBeNull();
  });

  it("clears the regex error once the value becomes valid", async () => {
    const user = userEvent.setup();
    render(<Harness validatorRegex={/^\d+$/} errorMessage="Numbers only" />);
    const input = screen.getByPlaceholderText("Type and press enter");
    await user.type(input, "12a");
    expect(screen.getByText("Numbers only")).toBeTruthy();
    await user.clear(input);
    await user.type(input, "123");
    expect(screen.queryByText("Numbers only")).toBeNull();
  });

  it("uses a custom validator when provided", async () => {
    const user = userEvent.setup();
    const customValidator = vi.fn((v: string) => v.startsWith("x"));
    render(<Harness customValidator={customValidator} errorMessage="Must start with x" />);
    const input = screen.getByPlaceholderText("Type and press enter");
    await user.type(input, "yes");
    expect(screen.getByText("Must start with x")).toBeTruthy();
    expect(customValidator).toHaveBeenCalled();
  });

  it("throws when the context hook is used outside the provider", () => {
    const Bad = () => {
      useChipsContext();
      return null;
    };
    const spy = vi.spyOn(console, "error").mockImplementation(() => {});
    expect(() => render(<Bad />)).toThrow(/ChipsInput components must be used/);
    spy.mockRestore();
  });
});

// #414 §6.1: optional props for the identity-provider Domains field. Without them the cases
// above show the component unchanged (C15).
describe("ChipsInput optional props (#414)", () => {
  const DomainHarness = ({
    initial = [],
    onInputValueChange,
  }: {
    initial?: string[];
    onInputValueChange?: (value: string) => void;
  }) => {
    const [value, setValue] = useState<string[]>(initial);
    return (
      <>
        <label htmlFor="domains">Domains</label>
        <ChipsInput
          value={value}
          onChange={setValue}
          normalize={(v) => v.toLowerCase()}
          validate={(v, current) => {
            if (!v.includes(".")) return "Not a domain";
            if (current.includes(v)) return `${v} is already in the list.`;
            return current.length >= 2 ? "Full" : null;
          }}
          onInputValueChange={onInputValueChange}
        >
          <ChipsInputList />
          <ChipsInputField id="domains" />
        </ChipsInput>
      </>
    );
  };

  it("normalize: adds the mapped, trimmed value as the chip", async () => {
    const user = userEvent.setup();
    render(<DomainHarness />);
    await user.type(screen.getByLabelText("Domains"), "  A.COM {Enter}");
    expect(screen.getByText("a.com")).toBeTruthy();
    expect((screen.getByLabelText("Domains") as HTMLInputElement).value).toBe("");
  });

  it("validate: shows its message, marks the field invalid and blocks Enter", async () => {
    const user = userEvent.setup();
    render(<DomainHarness />);
    const input = screen.getByLabelText("Domains");
    await user.type(input, "nodot");
    const message = screen.getByText("Not a domain");
    expect(input.getAttribute("aria-invalid")).toBe("true");
    expect(input.getAttribute("aria-describedby")).toBe(message.id);
    expect(message.id).not.toBe("");
    await user.keyboard("{Enter}");
    expect(screen.queryByRole("button", { name: "Remove nodot" })).toBeNull();
    await user.clear(input);
    expect(input.getAttribute("aria-invalid")).toBeNull();
    expect(input.getAttribute("aria-describedby")).toBeNull();
    expect(screen.queryByText("Not a domain")).toBeNull();
  });

  it("validate: gets the current chips, so a normalised duplicate is refused", async () => {
    const user = userEvent.setup();
    render(<DomainHarness initial={["a.com"]} />);
    await user.type(screen.getByLabelText("Domains"), "A.com{Enter}");
    expect(screen.getByText("a.com is already in the list.")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: /^Remove/ })).toHaveLength(1);
  });

  it("validate: re-checks on Enter after the chips changed", async () => {
    const user = userEvent.setup();
    render(<DomainHarness initial={["a.com", "b.com"]} />);
    const input = screen.getByLabelText("Domains");
    await user.type(input, "c.com");
    expect(screen.getByText("Full")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Remove b.com" }));
    await user.click(input);
    await user.keyboard("{Enter}");
    expect(screen.getByText("c.com")).toBeTruthy();
    expect(screen.queryByText("Full")).toBeNull();
  });

  it("onInputValueChange: reports every change, including the clear after a chip is added", async () => {
    const user = userEvent.setup();
    const onInputValueChange = vi.fn();
    render(<DomainHarness onInputValueChange={onInputValueChange} />);
    await user.type(screen.getByLabelText("Domains"), "x.io{Enter}");
    expect(onInputValueChange.mock.calls.map(([v]) => v)).toEqual(["x", "x.", "x.i", "x.io", ""]);
  });

  it("keyboard: Tab reaches each chip's remove button", async () => {
    const user = userEvent.setup();
    render(<DomainHarness initial={["a.com", "b.com"]} />);
    await user.tab();
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Remove a.com" }));
    await user.tab();
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Remove b.com" }));
  });
});
