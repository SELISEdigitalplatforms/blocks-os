import { useEffect, useRef, useState } from "react";
import { BaseEdge, EdgeLabelRenderer, EdgeProps, getBezierPath } from "@xyflow/react";
import { Trash } from "lucide-react";
import { useWorkflow } from "@/modules/logic/workflow/hooks";
import { useWorkflowStore } from "@/modules/logic/workflow/store";
import { handleDisplayLabel } from "@/modules/logic/workflow/utils/handle-labels";
import { getStatusStyles } from "@/modules/logic/workflow/utils/workflow-execution-editor.util";
import { useT } from "@seliseblocks/genesis-os";

/** Space between a source handle and its output's name on the edge, matching the input side's `mr-1.5`. */
const SOURCE_LABEL_GAP = 6;
/** Grace period before hiding the delete button, so the pointer can move from the edge onto it. */
const HOVER_HIDE_DELAY_MS = 150;

export const WorkflowEditorEdgeDefault = ({
  id,
  source,
  sourceX,
  sourceY,
  targetX,
  targetY,
  sourcePosition,
  targetPosition,
  markerEnd,
  style,
  sourceHandleId,
  selected,
  data,
}: EdgeProps) => {
  const { t } = useT("logic.workflow");
  const [edgePath, labelX, labelY] = getBezierPath({
    sourceX,
    sourceY,
    targetX,
    targetY,
    sourcePosition,
    targetPosition,
  });

  const { stepExecutionTraversedEdgeIds, executedNodes, editorMode, deleteEdge } = useWorkflow();
  const canDelete = editorMode === "editor";

  const [isHovered, setIsHovered] = useState(false);
  const hideTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const clearHideTimer = () => {
    if (hideTimer.current) {
      clearTimeout(hideTimer.current);
      hideTimer.current = null;
    }
  };
  const showDelete = () => {
    clearHideTimer();
    setIsHovered(true);
  };
  const hideDelete = () => {
    clearHideTimer();
    hideTimer.current = setTimeout(() => setIsHovered(false), HOVER_HIDE_DELAY_MS);
  };
  useEffect(() => clearHideTimer, []);
  // Selected too: touch screens have no hover, and a clicked edge is the one the user means.
  const isDeleteVisible = canDelete && (isHovered || !!selected);
  // Editor: traversed by the last step run. Execution editor: traversed in the viewed execution.
  const isTraversed = stepExecutionTraversedEdgeIds?.has(id) || data?.isExecutionTraversed === true;
  const executedNode = isTraversed ? executedNodes.find(n => n.nodeId === source) : undefined;
  const sourceNodeStatus = executedNode?.status;
  const executionStyles = sourceNodeStatus ? getStatusStyles(sourceNodeStatus) : undefined;

  const sourceNode = useWorkflowStore((state) => state.nodesMap[source]);
  const label = handleDisplayLabel(sourceNode, "source", sourceHandleId);

  let itemCountLabel = "";
  if (executedNode) {
    let count = 0;
    const isBranchingEdge = sourceHandleId && sourceHandleId !== "source";
    if (isBranchingEdge) {
      const branchCounts = executedNode.outputCountsByBranch;
      if (branchCounts) {
        const mappedKey =
          sourceHandleId === "if-true"
            ? "True"
            : sourceHandleId === "if-false"
              ? "False"
              : sourceHandleId;
        if (mappedKey && mappedKey in branchCounts) {
          count = branchCounts[mappedKey];
        } else if (sourceHandleId && sourceHandleId in branchCounts) {
          count = branchCounts[sourceHandleId];
        }
      }
    } else if (executedNode.outputItemCount !== undefined) {
      count = executedNode.outputItemCount;
    }

    if (count > 0) {
      itemCountLabel = t("WORKFLOW_EDITOR_EDGE_DEFAULT.ITEM_COUNT", { count });
    }
  }

  return (
    <>
      <g
        onMouseEnter={canDelete ? showDelete : undefined}
        onMouseLeave={canDelete ? hideDelete : undefined}
      >
        <BaseEdge
          id={id}
          path={edgePath}
          markerEnd={markerEnd}
          className={executionStyles?.edgeClass}
          style={{
            ...style,
            strokeWidth: style?.strokeWidth || 1,
            stroke: executionStyles?.edgeColor || (selected ? "hsl(var(--primary))" : style?.stroke),
          }}
        />
      </g>

      {(label || itemCountLabel || canDelete) && (
        <EdgeLabelRenderer>
          {/* The output's name sits right after its handle, as a Merge input's name sits right before its own,
              so each end of the edge reads at the node it belongs to. */}
          {label && (
            <div
              style={{
                position: "absolute",
                transform: `translate(${sourceX + SOURCE_LABEL_GAP}px, ${sourceY}px) translateY(-50%)`,
                pointerEvents: "none",
              }}
              className="whitespace-nowrap rounded-md border border-medium-emphasis bg-background px-1.5 py-0.5 text-[10px] tracking-wider text-medium-emphasis shadow-xs dark:border-accent dark:text-primary"
            >
              {label}
            </div>
          )}
          {(itemCountLabel || isDeleteVisible) && (
            <div
              style={{
                position: "absolute",
                transform: `translate(-50%, -50%) translate(${labelX}px,${labelY}px)`,
                pointerEvents: "all",
              }}
              className="nodrag nopan flex items-center gap-1"
              onMouseEnter={canDelete ? showDelete : undefined}
              onMouseLeave={canDelete ? hideDelete : undefined}
            >
              {itemCountLabel && (
                <div className="rounded-full bg-secondary px-2 py-0.5 text-[9px] font-semibold text-secondary-foreground shadow-xs">
                  {itemCountLabel}
                </div>
              )}
              {isDeleteVisible && (
                <button
                  type="button"
                  aria-label={t("WORKFLOW_EDITOR_EDGE_DEFAULT.DELETE_CONNECTION")}
                  title={t("WORKFLOW_EDITOR_EDGE_DEFAULT.DELETE_CONNECTION")}
                  onClick={(e) => {
                    e.stopPropagation();
                    clearHideTimer();
                    deleteEdge(id);
                  }}
                  className="flex h-6 w-6 cursor-pointer items-center justify-center rounded-md border border-border bg-background text-medium-emphasis shadow-xs transition-colors hover:border-destructive hover:bg-destructive/10 hover:text-destructive focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                >
                  <Trash className="h-3.5 w-3.5" />
                </button>
              )}
            </div>
          )}
        </EdgeLabelRenderer>
      )}
    </>
  );
};
