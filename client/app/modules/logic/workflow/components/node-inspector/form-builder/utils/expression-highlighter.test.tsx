import React from "react";
import { act, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { WorkflowStore } from "@/modules/logic/workflow/store";
import { ExpressionHighlighter } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter";

const VALID =
  "text-green-700 dark:text-green-300 bg-green-500/10 dark:bg-green-500/25 shadow-[inset_0_0_0_1px_rgba(34,197,94,0.55)] rounded-sm";
const INVALID =
  "text-red-700 dark:text-red-300 bg-red-500/10 dark:bg-red-500/25 shadow-[inset_0_0_0_1px_rgba(239,68,68,0.55)] rounded-sm";

const seedWebhook = (captured: { store?: WorkflowStore }) => (store: WorkflowStore) => {
  captured.store = store;
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  (store.getState() as any).addNode({
    id: "w",
    name: "Webhook",
    type: "webhook",
    position: { x: 0, y: 0 },
    parameters: {},
    data: { label: "Label only", name: "Data name" },
  });
};

const renderHighlighter = (value: string, isMultiline = true) => {
  const captured: { store?: WorkflowStore } = {};
  const utils = renderWithProviders(
    <ExpressionHighlighter value={value} isMultiline={isMultiline}>
      <textarea data-testid="control" value={value} readOnly={false} onChange={() => {}} />
    </ExpressionHighlighter>,
    { seedWorkflow: seedWebhook(captured) },
  );
  const backdrop = utils.container.querySelector('[aria-hidden="true"]') as HTMLElement;
  return { ...utils, backdrop, captured };
};

/** The backdrop's token spans, as [text, "valid" | "invalid"]. */
const tokenSpans = (backdrop: HTMLElement) =>
  Array.from(backdrop.querySelectorAll("span"))
    .filter((span) => span.className === VALID || span.className === INVALID)
    .map((span) => [span.textContent, span.className === VALID ? "valid" : "invalid"]);

describe("ExpressionHighlighter: server expression rules", () => {
  it("H12/H10: tokens use the exact class strings and the text between stays in plain spans", () => {
    const value = 'a {{$json.output.x-y}} b {{$json.output["x"]}} c';
    const { backdrop } = renderHighlighter(value);
    expect(tokenSpans(backdrop)).toEqual([
      ["{{$json.output.x-y}}", "valid"],
      ['{{$json.output["x"]}}', "invalid"],
    ]);
    const plain = Array.from(backdrop.querySelectorAll("span"))
      .filter((span) => span.className === "")
      .map((span) => span.textContent);
    expect(plain).toEqual(["a ", " b ", " c"]);
  });

  it("C12: the backdrop text is the control value, newlines and inner whitespace included", () => {
    const value = '{ "a": {{ $json.\nbody }},\n  "b": {{{$json.x}}} }';
    const { backdrop } = renderHighlighter(value);
    expect(backdrop.textContent).toBe(value);
    expect(tokenSpans(backdrop)).toEqual([
      ["{{ $json.\nbody }}", "valid"],
      ["{{$json.x}}", "valid"],
    ]);
  });

  it("C12: a trailing newline is still padded for a multi-line control", () => {
    const { backdrop } = renderHighlighter("{{$json.x}}\n");
    expect(backdrop.textContent).toBe("{{$json.x}}\n\n");
  });

  it("colours tokens the old tokenizer skipped: inner whitespace and no $", () => {
    const { backdrop } = renderHighlighter("{{ $json.x }} {{json.x}}", false);
    expect(tokenSpans(backdrop)).toEqual([
      ["{{ $json.x }}", "valid"],
      ["{{json.x}}", "invalid"],
    ]);
  });

  it("C9: a $node name matches node.name only, not data.label or data.name", () => {
    const { backdrop } = renderHighlighter(
      '{{$node["Webhook"].json.output}} {{$node["Label only"].json.output}} {{$node["Data name"].json.output}}',
    );
    expect(tokenSpans(backdrop).map(([, state]) => state)).toEqual(["valid", "invalid", "invalid"]);
  });

  it("H11: renaming a node in the store re-colours its $node tokens", () => {
    const { backdrop, captured } = renderHighlighter('{{$node["Webhook"].json.output.body}}');
    expect(tokenSpans(backdrop)[0][1]).toBe("valid");

    act(() => captured.store!.getState().updateNode("w", { name: "Hook" }));
    expect(tokenSpans(backdrop)[0][1]).toBe("invalid");

    act(() => captured.store!.getState().updateNode("w", { name: "Webhook" }));
    expect(tokenSpans(backdrop)[0][1]).toBe("valid");
  });

  it("C11: with highlighting disabled the child renders unchanged, with no backdrop", () => {
    const { container } = renderWithProviders(
      <ExpressionHighlighter value="{{$json.x}}" disableHighlighting>
        <input data-testid="plain" className="own" readOnly value="{{$json.x}}" />
      </ExpressionHighlighter>,
    );
    const input = screen.getByTestId("plain");
    expect(input.className).toBe("own");
    expect(input.getAttribute("style")).toBeNull();
    expect(container.querySelector('[aria-hidden="true"]')).toBeNull();
  });
});
