"use client";

import { useState } from "react";
import { ReactFlowProvider } from "@xyflow/react";
import { WorkflowStoreProvider } from "@/modules/logic/workflow/store";
import { VersionHistorySidebar } from "@/modules/logic/workflow/components/version-history-sidebar/version-history-sidebar";
import { WorkflowVersionEditor } from "@/modules/logic/workflow/components/workflow-version/workflow-version-editor";
import { WorkflowVersion } from "@/modules/logic/workflow/models/workflow.model";

interface WorkflowVersionsProps {
  onClose?: () => void;
  sidebarPosition?: "left" | "right";
}

export const WorkflowVersions = ({ onClose, sidebarPosition = "right" }: WorkflowVersionsProps) => {
  const [selectedVersion, setSelectedVersion] = useState<WorkflowVersion | null>(null);

  return (
    <ReactFlowProvider>
      <WorkflowStoreProvider>
        <div className="flex h-full w-full">
          {sidebarPosition === "left" && (
            <VersionHistorySidebar 
              onClose={onClose}
              onSelectVersion={(version) => setSelectedVersion(version)}
              selectedVersionId={selectedVersion?.itemId}
            />
          )}
          <div className={`relative h-full flex-1 ${sidebarPosition === "right" ? "border-r" : "border-l"}`}>
            <WorkflowVersionEditor version={selectedVersion} />
          </div>
          {sidebarPosition === "right" && (
            <VersionHistorySidebar 
              onClose={onClose}
              onSelectVersion={(version) => setSelectedVersion(version)}
              selectedVersionId={selectedVersion?.itemId}
            />
          )}
        </div>
      </WorkflowStoreProvider>
    </ReactFlowProvider>
  );
};
