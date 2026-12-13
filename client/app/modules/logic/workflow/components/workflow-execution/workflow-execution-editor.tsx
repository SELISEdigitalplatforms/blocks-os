import {
  useGetWorkflowExecutionById,
  useResumeWorkflowExecution,
  useWorkflow,
} from "@/modules/logic/workflow/hooks";
import { Background, BackgroundVariant, ReactFlow } from "@xyflow/react";
import { useEffect, useState } from "react";
import { Loader2, Play, ScrollText, SquareDashedMousePointer } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { ExecutionLogsPanel } from "@/modules/logic/workflow/components/workflow-execution/execution-logs-panel";
import {
  WorkflowEditorDefaultEdgeOptions,
  WorkflowEditorNodeTypes,
} from "@/modules/logic/workflow/components/workflow-editor-nodes";
import { WorkflowEditorEdgeTypes } from "@/modules/logic/workflow/components/workflow-editor-edges";
import {
  getStatusStyles,
  buildExecutedSubgraph,
} from "@/modules/logic/workflow/utils/workflow-execution-editor.util";
import { NodeInspector } from "@/modules/logic/workflow/components/node-inspector";
import { EditorFitConfig, WorkflowEditorControls } from "@/modules/logic/workflow/components/workflow-editor-controls";

import { getStatusConfig, shownExecutionStatus, WorkflowExecutionStatus } from "@/modules/logic/workflow/utils/workflow-execution-list.util";
import { WorkflowExecutionMode } from "@/modules/logic/workflow/models/workflow.model";
import { WorkflowExecution } from "@/modules/logic/workflow/types/workflow.service.type";
import { Workflow } from "@/modules/logic/workflow/models/workflow.model";
import { cn } from "@/lib/utils";
import { upgradeNode } from "@/modules/logic/workflow/utils/node-upgraders";
import { useT } from "@seliseblocks/genesis-os";

export const WorkflowExecutionEditor = ({
  execution,
  onCopyToEditor,
}: {
  execution?: WorkflowExecution;
  /** Puts this run's workflow (as it was when the run started) into the editor. */
  onCopyToEditor?: (snapshot: Workflow) => void;
}) => {
  const { t } = useT("logic.workflow");
  const id = execution?.id || "";
  const { setWorkflow, onNodeClick, selectedNode, deselectNode, setEditorMode, setExecutionMode } = useWorkflow();
  const { data: responseData, isFetched, isLoading } = useGetWorkflowExecutionById({
    executionId: id,
  });

  const data = responseData?.data;
  const status = data?.status ?? execution?.status;
  // What the badge says; `status` (as stored) still decides Resume, which the server allows only on Failed.
  const shownStatus = shownExecutionStatus(status, data?.nodeExecutions);

  // Resume: only a failed production run. Completed steps are not run again; only a function step skips its already-done items.
  const resume = useResumeWorkflowExecution();
  const [resumeError, setResumeError] = useState<string | null>(null);
  const canResume =
    status === WorkflowExecutionStatus.Failed && execution?.executionMode === WorkflowExecutionMode.Production;
  const onResume = () => {
    setResumeError(null);
    resume.mutate(
      { executionId: id },
      {
        onSuccess: (result) => {
          if (!result?.isSuccess) setResumeError(result?.error ?? t("WORKFLOW_EXECUTION_EDITOR.THIS_RUN_CANNOT_BE"));
        },
        onError: () => setResumeError(t("WORKFLOW_EXECUTION_EDITOR.THIS_RUN_CANNOT_BE")),
      },
    );
  };

  // At most one right-side panel: opening the logs closes the Node Inspector, and selecting a node closes the logs.
  const [logsOpen, setLogsOpen] = useState(false);
  const toggleLogs = () => {
    if (!logsOpen) deselectNode();
    setLogsOpen(!logsOpen);
  };
  const [previousSelectedNode, setPreviousSelectedNode] = useState(selectedNode);
  if (selectedNode !== previousSelectedNode) {
    setPreviousSelectedNode(selectedNode);
    if (selectedNode) setLogsOpen(false);
  }

  useEffect(() => {
    setEditorMode("execution");
    if (execution) {
      setExecutionMode(execution.executionMode);
    }
  }, [setEditorMode, setExecutionMode, execution]);

  useEffect(() => {
    if (data?.workflowSnapshot && isFetched) {
      // Snapshot nodes may be v1 without a handle; upgrade them first so branching edges are recognised.
      const workflowData = { ...data.workflowSnapshot, nodes: data.workflowSnapshot.nodes.map(upgradeNode) };

      // Build the actually-executed subgraph via BFS
      const { reachableNodeIds, traversedEdgeIds } = buildExecutedSubgraph(
        workflowData.nodes,
        workflowData.edges,
        data.nodeExecutions,
        data.items,
      );

      const nodeExecutionMap = new Map(
        data.nodeExecutions.map((ne) => [ne.nodeId, ne]),
      );

      // Style nodes — only colour nodes on the executed path
      workflowData.nodes.forEach((node) => {
        node.data = {
          ...node.data,
          isWorkflowExecuted: true,
          hasToolbar: false,
          hasHandleArrow: false,
        };

        if (reachableNodeIds.has(node.id)) {
          const execNode = nodeExecutionMap.get(node.id)!;
          const styles = getStatusStyles(execNode.status);
          node.className = styles.nodeClass;
          node.data.executionStatus = execNode.status;
        }
      });

      // Style edges — only colour edges that were actually traversed
      for (const edge of workflowData.edges) {
        if (traversedEdgeIds.has(edge.id)) {
          const sourceExec = nodeExecutionMap.get(edge.source);
          if (sourceExec) {
            const styles = getStatusStyles(sourceExec.status);
            edge.markerEnd = {
              type: "arrow",
              color: styles.edgeColor,
              height: 25,
              width: 25,
            };
            edge.className = styles.edgeClass;
            edge.style = { stroke: styles.edgeColor };
            // Lets the edge show its "n items" count, as the editor does after a step run.
            edge.data = { ...edge.data, isExecutionTraversed: true };
          }
        }
      }

      workflowData.items = data.items;
      workflowData.nodeExecutions = data.nodeExecutions;
      setWorkflow(workflowData);
    }
  }, [data, isFetched, setWorkflow]);

  if (!id) {
    return (
      <div className="flex h-full w-full items-center justify-center text-muted-foreground">
        {t("WORKFLOW_EXECUTION_EDITOR.SELECT_AN_EXECUTION_TO")}
      </div>
    );
  }
  if (isLoading) {
    return (
      <div className="flex h-full w-full items-center justify-center text-muted-foreground">
        <Loader2 className="h-10 w-10 animate-spin text-primary" />
      </div>
    );
  }
  return (
    <div className="relative h-full w-full flex-1">
      <ReactFlow
        nodes={data?.workflowSnapshot.nodes || []}
        edges={data?.workflowSnapshot.edges || []}
        // onNodesChange={onNodesChange}
        // onEdgesChange={onEdgesChange}
        // onConnect={onConnect}
        onNodeClick={onNodeClick}
        // isValidConnection={isValidConnection}
        nodeTypes={WorkflowEditorNodeTypes}
        defaultEdgeOptions={WorkflowEditorDefaultEdgeOptions}
        edgeTypes={WorkflowEditorEdgeTypes}
        className="bg-background"
        fitView={EditorFitConfig.fitView}
        fitViewOptions={EditorFitConfig.fitViewOptions}
      >
        <Background
          variant={BackgroundVariant.Cross}
          gap={15}
          size={1.2}
          className="bg-surface-app opacity-60"
        />
        <WorkflowEditorControls readonly />
      </ReactFlow>
      {execution && (
        <div className="absolute left-4 top-4 z-50 flex items-center gap-2">
          <div className="flex items-center gap-2 rounded-md border bg-background/95 px-3 py-2 shadow-xs backdrop-blur-xs">
            <span className="text-sm font-medium">{t("WORKFLOW_EXECUTION_EDITOR.STATUS")}</span>
            <div className="flex items-center gap-1.5">
              <div
                className={cn(
                  "h-2 w-2 rounded-full",
                  getStatusConfig(shownStatus ?? execution.status).color,
                )}
              ></div>
              <span
                className={cn(
                  "text-sm font-medium",
                  getStatusConfig(shownStatus ?? execution.status).textClass,
                )}
              >
                {getStatusConfig(shownStatus ?? execution.status).label}
              </span>
            </div>
          </div>
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                variant="outline"
                size="sm"
                className="h-9 w-9 p-0 bg-background/95"
                onClick={toggleLogs}
                aria-pressed={logsOpen}
                aria-label={t("WORKFLOW_EXECUTION_EDITOR.EXECUTION_LOGS")}
                data-testid="execution-logs-button"
              >
                <ScrollText className="h-4 w-4" />
              </Button>
            </TooltipTrigger>
            <TooltipContent>
              <p>{t("WORKFLOW_EXECUTION_EDITOR.EXECUTION_LOGS")}</p>
            </TooltipContent>
          </Tooltip>
          {onCopyToEditor && (
            <Tooltip>
              <TooltipTrigger asChild>
                <Button
                  variant="outline"
                  size="sm"
                  className="h-9 w-9 p-0 bg-background/95"
                  onClick={() => data?.workflowSnapshot && onCopyToEditor(data.workflowSnapshot)}
                  disabled={!data?.workflowSnapshot}
                  aria-label={t("WORKFLOW_EXECUTION_EDITOR.COPY_TO_EDITOR")}
                  data-testid="execution-copy-to-editor-button"
                >
                  <SquareDashedMousePointer className="h-4 w-4" />
                </Button>
              </TooltipTrigger>
              <TooltipContent>
                <p>{t("WORKFLOW_EXECUTION_EDITOR.COPY_TO_EDITOR")}</p>
              </TooltipContent>
            </Tooltip>
          )}
          {canResume && (
            <Button
              variant="outline"
              size="sm"
              className="gap-2 bg-background/95"
              onClick={onResume}
              disabled={resume.isPending}
              title={t("WORKFLOW_EXECUTION_EDITOR.CONTINUE_FROM_THE_FAILED")}
              data-testid="execution-resume-button"
            >
              {resume.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <Play className="h-4 w-4" />} {t("WORKFLOW_EXECUTION_EDITOR.RESUME")}
            </Button>
          )}
          {resumeError && (
            <span className="rounded-md bg-background/95 px-2 py-1 text-sm text-destructive" role="alert">
              {resumeError}
            </span>
          )}
        </div>
      )}
      {selectedNode && <NodeInspector key={selectedNode.id} />}
      {execution && (
        <ExecutionLogsPanel
          execution={execution}
          nodeExecutions={data?.nodeExecutions ?? []}
          open={logsOpen}
          onOpenChange={setLogsOpen}
        />
      )}
    </div>
  );
};
