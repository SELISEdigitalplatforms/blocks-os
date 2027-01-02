import { act, render, screen, fireEvent } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

vi.stubGlobal("matchMedia", (query: string) => ({
  matches: false,
  media: query,
  onchange: null,
  addListener: vi.fn(),
  removeListener: vi.fn(),
  addEventListener: vi.fn(),
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn(),
}));

vi.stubGlobal(
  "ResizeObserver",
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
);

Element.prototype.scrollIntoView = vi.fn();

import { DropdownSearchInput } from "./dropdown-search-input";

const options = [
  { label: "Name", value: "name" },
  { label: "Email", value: "email" },
];

describe("DropdownSearchInput", () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.runOnlyPendingTimers();
    vi.useRealTimers();
  });

  it("renders the current search value", () => {
    render(
      <DropdownSearchInput
        options={options}
        value={{ selected: "name", value: "acme" }}
        onChange={vi.fn()}
      />,
    );
    const input = screen.getByPlaceholderText("Search...") as HTMLInputElement;
    expect(input.value).toBe("acme");
  });

  it("debounces onChange while typing, preserving the selected column", () => {
    const onChange = vi.fn();
    render(
      <DropdownSearchInput
        options={options}
        value={{ selected: "name", value: "" }}
        onChange={onChange}
      />,
    );
    const input = screen.getByPlaceholderText("Search...") as HTMLInputElement;

    fireEvent.change(input, { target: { value: "bob" } });
    expect(onChange).not.toHaveBeenCalled();

    vi.advanceTimersByTime(300);
    expect(onChange).toHaveBeenCalledWith({ selected: "name", value: "bob" });
  });

  it("clears the value immediately via the clear button", () => {
    const onChange = vi.fn();
    render(
      <DropdownSearchInput
        options={options}
        value={{ selected: "name", value: "bob" }}
        onChange={onChange}
      />,
    );

    // The last button in the row is the clear (X) button.
    const buttons = screen.getAllByRole("button");
    fireEvent.click(buttons[buttons.length - 1]);
    expect(onChange).toHaveBeenCalledWith({ selected: "name", value: "" });
  });

  // os#660 §6.5 (#586): a field change or the clear button ends the search that is still waiting.
  describe("a waiting search (#586)", () => {
    const typeThenPickEmail = (keepValueOnTypeChange: boolean) => {
      const onChange = vi.fn();
      render(
        <DropdownSearchInput
          options={options}
          value={{ selected: "name", value: "" }}
          onChange={onChange}
          debounceMs={2000}
          keepValueOnTypeChange={keepValueOnTypeChange}
        />,
      );
      fireEvent.change(screen.getByPlaceholderText("Search..."), {
        target: { value: "ann@example.com" },
      });
      act(() => vi.advanceTimersByTime(1000));
      fireEvent.keyDown(screen.getByRole("combobox"), { key: "Enter" });
      fireEvent.click(screen.getByRole("option", { name: "Email" }));
      act(() => vi.advanceTimersByTime(3000));
      return onChange;
    };

    it("field change cancels: the text is searched once, in the new field (H18, H19)", () => {
      const onChange = typeThenPickEmail(true);
      expect(onChange).toHaveBeenCalledExactlyOnceWith({
        selected: "email",
        value: "ann@example.com",
      });
      expect(screen.getByRole("combobox").textContent).toContain("Email");
    });

    it("field change cancels without keeping the text: the text stays cleared (H21)", () => {
      const onChange = typeThenPickEmail(false);
      expect(onChange).toHaveBeenCalledExactlyOnceWith({ selected: "email", value: "" });
      expect((screen.getByPlaceholderText("Search...") as HTMLInputElement).value).toBe("");
    });

    it("clear cancels: the cleared text is not searched again (H20)", () => {
      const onChange = vi.fn();
      render(
        <DropdownSearchInput
          options={options}
          value={{ selected: "name", value: "bob" }}
          onChange={onChange}
          debounceMs={2000}
        />,
      );
      fireEvent.change(screen.getByPlaceholderText("Search..."), { target: { value: "bobby" } });
      const buttons = screen.getAllByRole("button");
      fireEvent.click(buttons[buttons.length - 1]);
      act(() => vi.advanceTimersByTime(3000));
      expect(onChange).toHaveBeenCalledExactlyOnceWith({ selected: "name", value: "" });
      expect((screen.getByPlaceholderText("Search...") as HTMLInputElement).value).toBe("");
    });

    it("typing without a field change still searches after the delay (C16)", () => {
      const onChange = vi.fn();
      render(
        <DropdownSearchInput
          options={options}
          value={{ selected: "name", value: "" }}
          onChange={onChange}
          debounceMs={2000}
        />,
      );
      fireEvent.change(screen.getByPlaceholderText("Search..."), { target: { value: "ann" } });
      act(() => vi.advanceTimersByTime(1999));
      expect(onChange).not.toHaveBeenCalled();
      act(() => vi.advanceTimersByTime(1));
      expect(onChange).toHaveBeenCalledExactlyOnceWith({ selected: "name", value: "ann" });
    });
  });
});
