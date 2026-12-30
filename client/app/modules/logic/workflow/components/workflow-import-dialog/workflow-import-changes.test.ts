import { describe, expect, it } from "vitest";
import {
  readChanges,
  removedOnly,
  withoutRemoved,
} from "@/modules/logic/workflow/components/workflow-import-dialog/workflow-import-changes";

const current = {
  nodes: [
    { id: "a", name: "Webhook" },
    { id: "b", name: "Old step" },
  ],
};
const incoming = {
  nodes: [
    { id: "a", name: "Webhook" },
    { id: "c", name: "Ask AI" },
  ],
};

describe("readChanges", () => {
  it("names steps, keeps the field, and marks steps and connections for the two canvases", () => {
    const { lines, nodeMarks, edgeMarks } = readChanges(
      [
        { field: "name", mine: "Old", incoming: "New" },
        { field: "nodes[a].parameters.url", mine: "https://stg", incoming: "https://dev" },
        { field: "nodes[b]", mine: { id: "b" }, incoming: null },
        { field: "nodes[c]", mine: null, incoming: { id: "c" } },
        { field: "edges[a->main->c->in]", mine: null, incoming: { source: "a" } },
      ],
      current,
      incoming,
    );

    expect(
      lines.map(({ subject, field, mark, before, after }) => ({
        subject,
        field,
        mark,
        before,
        after,
      })),
    ).toEqual([
      { subject: "", field: "name", mark: "changed", before: "Old", after: "New" },
      {
        subject: "Webhook",
        field: "url",
        mark: "changed",
        before: "https://stg",
        after: "https://dev",
      },
      { subject: "Old step", field: "", mark: "removed", before: null, after: null },
      { subject: "Ask AI", field: "", mark: "added", before: null, after: null },
      { subject: "Webhook → Ask AI", field: "", mark: "added", before: null, after: null },
    ]);
    expect(nodeMarks).toEqual({ a: "changed", b: "removed", c: "added" });
    expect(edgeMarks).toEqual({ "a->main->c->in": "added" });
    expect(removedOnly(nodeMarks)).toEqual({ b: "removed" });
    expect(withoutRemoved(nodeMarks)).toEqual({ a: "changed", c: "added" });
  });

  it("a whole added or removed step is not downgraded by a field change of the same step", () => {
    const { nodeMarks } = readChanges(
      [
        { field: "nodes[c]", mine: null, incoming: { id: "c" } },
        { field: "nodes[c].name", mine: null, incoming: "Ask AI" },
      ],
      current,
      incoming,
    );
    expect(nodeMarks).toEqual({ c: "added" });
  });
});
