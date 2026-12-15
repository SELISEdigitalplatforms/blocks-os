import { tStatic } from "@seliseblocks/genesis-os";
import type { FunctionStepWarning } from "@/modules/logic/workflow/utils/function-step-warnings";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, `NODE_SCHEMA_ACTION_FUNCTION.${key}`, options);

const warningText = (warning: FunctionStepWarning): string => {
  switch (warning.kind) {
    case "notDeployed":
      return t("WARNING_NOT_DEPLOYED", { id: warning.functionId });
    case "noHttpTrigger":
      return t("WARNING_NO_HTTP", { id: warning.functionId });
    case "needsSignedInCaller":
      return t("WARNING_NEEDS_SIGNED_IN_CALLER");
    case "accessRules":
      return t("WARNING_ACCESS_RULES", {
        rules: [...warning.roles.map((role) => t("ROLE", { name: role })), ...warning.permissions.map((p) => t("PERMISSION", { name: p }))].join(", "),
      });
  }
};

/** The step's warnings as one text, or "" when there is none. */
export const functionStepWarningText = (warnings: readonly FunctionStepWarning[]): string =>
  warnings.map(warningText).join(" ");

