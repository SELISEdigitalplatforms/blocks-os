import { useEffect, useMemo } from "react";
import {
  Background,
  BackgroundVariant,
  ReactFlow,
  useReactFlow,
  useStore,
  type Edge,
  type Node,
} from "@xyflow/react";
import {
  WorkflowEditorDefaultEdgeOptions,
  WorkflowEditorNodeTypes,
} from "@/modules/logic/workflow/components/workflow-editor-nodes";
import { WorkflowEditorEdgeTypes } from "@/modules/logic/workflow/components/workflow-editor-edges";
import { WorkflowStoreProvider, useWorkflowStore } from "@/modules/logic/workflow/store";
import type { Workflow } from "@/modules/logic/workflow/models/workflow.model";
import { cn } from "@/lib/utils";
import type { ChangeMark } from "./workflow-import-changes";

type ItemNode = {
  id: string;
  type?: string;
  position?: { x: number; y: number };
  [key: string]: unknown;
};

type ItemEdge = {
  id?: string;
  source: string;
  target: string;
  sourceHandle?: string;
  targetHandle?: string;
};

export type CompareItem = {
  nodes?: ItemNode[];
  edges?: ItemEdge[];
  [key: string]: unknown;
};

type Props = Readonly<{
  /** The workflow to draw, in the export file's shape. */
  item: CompareItem;
  /** The label on the canvas, e.g. "Here now" or "After import". */
  title: string;
  /** Step id → how it changed; steps without a mark are drawn as they are. */
  nodeMarks?: Record<string, ChangeMark>;
  /** Connection key (see `edgeKey`) → how it changed. */
  edgeMarks?: Record<string, ChangeMark>;
  /** The colour of the dot next to the title. */
  tone?: "muted" | "primary";
}>;

/** The key of a connection: the same steps through the same handles. Matches the server's change list. */
export const edgeKey = (edge: ItemEdge) =>
  [edge.source, edge.sourceHandle ?? "", edge.target, edge.targetHandle ?? ""].join("->");

const MARK_NODE: Record<ChangeMark, string> = {
  added:
    "after:absolute after:-right-2.5 after:-top-2.5 after:flex after:h-5 after:w-5 after:items-center after:justify-center after:rounded-full after:border-2 after:border-white after:text-[11px] after:font-bold after:leading-none after:text-white rounded-xl outline outline-2 outline-offset-4 outline-success after:bg-success after:content-['+']",
  changed:
    "after:absolute after:-right-2.5 after:-top-2.5 after:flex after:h-5 after:w-5 after:items-center after:justify-center after:rounded-full after:border-2 after:border-white after:text-[11px] after:font-bold after:leading-none after:text-white rounded-xl outline outline-2 outline-offset-4 outline-warning-500 after:bg-warning-500 after:content-['~']",
  removed:
    "after:absolute after:-right-2.5 after:-top-2.5 after:flex after:h-5 after:w-5 after:items-center after:justify-center after:rounded-full after:border-2 after:border-white after:text-[11px] after:font-bold after:leading-none after:text-white rounded-xl outline-dashed outline-2 outline-offset-4 outline-error opacity-70 after:bg-error after:content-['−']",
};

const MARK_TEXT: Record<ChangeMark, string> = { added: "+", changed: "~", removed: "−" };

const MARK_EDGE: Record<ChangeMark, React.CSSProperties> = {
  added: { stroke: "var(--color-success)", strokeWidth: 2 },
  changed: { stroke: "var(--color-warning-500)", strokeWidth: 2 },
  removed: { stroke: "var(--color-error)", strokeWidth: 2, strokeDasharray: "5 4" },
};

const FIT = { padding: 0.15, minZoom: 0.15, maxZoom: 0.9 };

/**
 * Fits the whole workflow into view once every step has its size, and again whenever the canvas changes size
 * (the dialog grows while it opens, so xyflow's own first fit is made on a canvas that is still small).
 */
const FitToView = () => {
  const { fitView } = useReactFlow();
  const measured = useStore(
    (state) =>
      state.width > 0 &&
      state.nodeLookup.size > 0 &&
      [...state.nodeLookup.values()].every((node) => !!node.measured.width),
  );
  const size = useStore((state) => `${state.width}x${state.height}`);
  useEffect(() => {
    if (!measured) return;
    // One frame later, so the size xyflow just took is the one it fits to.
    const frame = requestAnimationFrame(() => void fitView(FIT));
    return () => cancelAnimationFrame(frame);
  }, [measured, size, fitView]);
  return null;
};

/** Puts the item into this canvas's own workflow store, which the editor's node components read. */
const Canvas = ({ item, title, nodeMarks = {}, edgeMarks = {}, tone = "muted" }: Props) => {
  const setWorkflow = useWorkflowStore((state) => state.setWorkflow);
  const setEditorMode = useWorkflowStore((state) => state.setEditorMode);

  const nodes = useMemo<Node[]>(
    () =>
      (item.nodes ?? []).map((node) => {
        const mark = nodeMarks[node.id];
        return {
          ...node,
          id: node.id,
          type: node.type,
          position: node.position ?? { x: 0, y: 0 },
          draggable: false,
          selectable: false,
          connectable: false,
          className: mark ? MARK_NODE[mark] : undefined,
          data: {
            isWorkflowExecuted: true,
            hasToolbar: false,
            hasHandleArrow: false,
            compareMark: mark,
          },
        } as Node;
      }),
    [item, nodeMarks],
  );

  const edges = useMemo<Edge[]>(
    () =>
      (item.edges ?? []).map((edge, index) => {
        const mark = edgeMarks[edgeKey(edge)];
        return {
          id: edge.id ?? `e-${index}`,
          source: edge.source,
          target: edge.target,
          sourceHandle: edge.sourceHandle,
          targetHandle: edge.targetHandle,
          selectable: false,
          style: mark ? MARK_EDGE[mark] : undefined,
        } as Edge;
      }),
    [item, edgeMarks],
  );

  // The editor's node components read the store, so the canvas is drawn only once the store holds this item;
  // otherwise xyflow measures empty nodes and fits the view to nothing.
  const loaded = useWorkflowStore(
    (state) => Object.keys(state.nodesMap).length > 0 || nodes.length === 0,
  );
  useEffect(() => {
    setEditorMode("version");
    setWorkflow({ ...(item as object), nodes, edges } as unknown as Workflow);
  }, [item, nodes, edges, setWorkflow, setEditorMode]);

  return (
    <div className="relative h-full min-h-0 w-full min-w-0" data-testid="workflow-compare-canvas">
      {loaded ? (
        <ReactFlow
          nodes={nodes}
          edges={edges}
          nodeTypes={WorkflowEditorNodeTypes}
          edgeTypes={WorkflowEditorEdgeTypes}
          defaultEdgeOptions={WorkflowEditorDefaultEdgeOptions}
          nodesDraggable={false}
          nodesConnectable={false}
          elementsSelectable={false}
          zoomOnDoubleClick={false}
          fitView
          fitViewOptions={FIT}
          minZoom={0.15}
          proOptions={{ hideAttribution: true }}
          className="bg-background"
        >
          <FitToView />
          <Background
            variant={BackgroundVariant.Dots}
            gap={15}
            size={1.2}
            className="bg-surface-app opacity-60"
          />
        </ReactFlow>
      ) : null}
      {Object.entries(nodeMarks).length ? (
        <MarkBadges nodes={item.nodes ?? []} marks={nodeMarks} />
      ) : null}
      <span className="absolute left-3 top-3 z-10 flex items-center gap-1.5 rounded-full border bg-background px-2.5 py-1 text-xs font-semibold text-medium-emphasis">
        <i
          aria-hidden="true"
          className={cn(
            "block h-2 w-2 rounded-full",
            tone === "primary" ? "bg-primary" : "bg-neutral-400",
          )}
        />
        {title}
      </span>
    </div>
  );
};

/** A text list of the marks for screen readers (the outlines are visual only). */
const MarkBadges = ({
  nodes,
  marks,
}: Readonly<{ nodes: ItemNode[]; marks: Record<string, ChangeMark> }>) => (
  <ul className="sr-only">
    {nodes
      .filter((node) => marks[node.id])
      .map((node) => (
        <li key={node.id}>
          {MARK_TEXT[marks[node.id]]} {String(node.name ?? node.id)}
        </li>
      ))}
  </ul>
);

/** One read-only workflow canvas for the import compare, drawn with the editor's own node components. */
export const WorkflowCompareCanvas = (props: Props) => (
  <WorkflowStoreProvider>
    <Canvas {...props} />
  </WorkflowStoreProvider>
);
