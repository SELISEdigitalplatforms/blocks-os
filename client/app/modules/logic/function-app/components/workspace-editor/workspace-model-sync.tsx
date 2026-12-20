import type { Monaco } from "@monaco-editor/react";
import { useWorkspaceModels } from "@/modules/logic/function-app/components/workspace-editor/use-workspace-models";

/** Renders nothing: keeps one Monaco model per project file while a code editor is mounted. */
export const WorkspaceModelSync = ({ monaco }: Readonly<{ monaco: Monaco }>) => {
  useWorkspaceModels(monaco);
  return null;
};
