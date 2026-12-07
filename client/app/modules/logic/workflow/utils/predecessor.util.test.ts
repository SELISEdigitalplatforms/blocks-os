import { describe, it, expect } from "vitest";
import type { Edge } from "@xyflow/react";
import { getAllPredecessors, getInputPanelPredecessors } from "@/modules/logic/workflow/utils/predecessor.util";
import type { ExecutedItem } from "@/modules/logic/workflow/models/workflow.model";
import type { EditorNode } from "@/modules/logic/workflow/models/node.model";

const node = (id: string) => ({ id }) as unknown as EditorNode;
const edge = (id: string, source: string, target: string) =>
  ({ id, source, target }) as unknown as Edge;

const nodesMap: Record<string, EditorNode> = {
  a: node("a"),
  b: node("b"),
  c: node("c"),
  d: node("d"),
};

describe("getAllPredecessors", () => {
  describe("static graph (no execution data)", () => {
    it("returns direct and transitive predecessors", () => {
      // a -> b -> c
      const edgesMap = {
        e1: edge("e1", "a", "b"),
        e2: edge("e2", "b", "c"),
      };
      const result = getAllPredecessors("c", nodesMap, edgesMap);
      expect(result.map((n) => n.id).sort()).toEqual(["a", "b"]);
    });

    it("returns an empty array for a root node with no incoming edges", () => {
      const edgesMap = { e1: edge("e1", "a", "b") };
      expect(getAllPredecessors("a", nodesMap, edgesMap)).toEqual([]);
    });

    it("does not include the node itself even in a cycle", () => {
      // a -> b -> a (cycle)
      const edgesMap = {
        e1: edge("e1", "a", "b"),
        e2: edge("e2", "b", "a"),
      };
      const result = getAllPredecessors("a", nodesMap, edgesMap);
      expect(result.map((n) => n.id)).not.toContain("a");
      expect(result.map((n) => n.id)).toContain("b");
    });

    it("filters out predecessor ids missing from nodesMap", () => {
      const edgesMap = { e1: edge("e1", "ghost", "b") };
      expect(getAllPredecessors("b", nodesMap, edgesMap)).toEqual([]);
    });
  });

  describe("execution data path", () => {
    const item = (
      itemId: string,
      nodeId: string,
      parentItemIds: string[] | null,
    ) =>
      ({
        itemId,
        nodeId,
        parentItemIds,
        itemIndex: 0,
      }) as unknown as ExecutedItem;

    it("walks parentItemIds to build the predecessor set", () => {
      const executedItems = [
        item("i-a", "a", null),
        item("i-b", "b", ["i-a"]),
        item("i-c", "c", ["i-b"]),
      ];
      const result = getAllPredecessors("c", nodesMap, {}, executedItems);
      expect(result.map((n) => n.id).sort()).toEqual(["a", "b"]);
    });

    it("falls back to the static graph when the node has no executed items", () => {
      const executedItems = [item("i-a", "a", null)];
      const edgesMap = { e1: edge("e1", "a", "b") };
      const result = getAllPredecessors("b", nodesMap, edgesMap, executedItems);
      expect(result.map((n) => n.id)).toEqual(["a"]);
    });
  });
});

describe("getInputPanelPredecessors", () => {
  const item = (itemId: string, nodeId: string, parentItemIds: string[] | null) =>
    ({ itemId, nodeId, parentItemIds, itemIndex: 0 }) as unknown as ExecutedItem;

  // Merge shape: a -> c, b -> c, with d -> b upstream of b.
  const edgesMap = {
    e1: edge("e1", "a", "c"),
    e2: edge("e2", "b", "c"),
    e3: edge("e3", "d", "b"),
  };

  it("lists a connected parent that ran but produced no items, after the ones with items", () => {
    // a returned [] (no items); b had items and fed c.
    const executedItems = [item("i-d", "d", null), item("i-b", "b", ["i-d"]), item("i-c", "c", ["i-b"])];
    const fromExecution = getAllPredecessors("c", nodesMap, edgesMap, executedItems).map((n) => n.id);
    expect(fromExecution).not.toContain("a");

    const result = getInputPanelPredecessors("c", nodesMap, edgesMap, executedItems).map((n) => n.id);
    expect(result.slice(0, fromExecution.length)).toEqual(fromExecution);
    expect(result.slice(fromExecution.length)).toEqual(["a"]);
  });

  it("matches the static graph when the node has no executed items", () => {
    const result = getInputPanelPredecessors("c", nodesMap, edgesMap, [item("i-d", "d", null)]);
    expect(result.map((n) => n.id)).toEqual(getAllPredecessors("c", nodesMap, edgesMap).map((n) => n.id));
  });

  it("lists each node once and never the node itself", () => {
    const executedItems = [item("i-a", "a", null), item("i-c", "c", ["i-a"])];
    const result = getInputPanelPredecessors("c", nodesMap, edgesMap, executedItems).map((n) => n.id);
    expect(result[0]).toBe("a");
    expect(result.slice().sort()).toEqual(["a", "b", "d"]);
  });
});
