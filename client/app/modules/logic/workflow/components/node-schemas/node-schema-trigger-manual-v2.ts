import { NodeGuideTriggerManualV2 } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import { tStatic } from "@seliseblocks/genesis-os";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

// The Manual Trigger has no settings of its own: the notice is display-only and never stored (transient).
export const NodeSchemaTriggerManualV2: NodeSchemaDefinition = {
  guide: NodeGuideTriggerManualV2,
  schema: {
    type: "manual",
    category: "trigger",
    version: "v2",
    parameters: [
      {
        id: "notice",
        type: "display",
        get label() {
          return tStatic(
            LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE,
            "NODE_SCHEMA_TRIGGER_MANUAL_V2.HOW_THIS_TRIGGER_RUNS",
          );
        },
        key: "notice",
        transient: true,
        displayValue: () =>
          tStatic(
            LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE,
            "NODE_SCHEMA_TRIGGER_MANUAL_V2.STARTS_A_TEST_RUN",
          ),
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: {},
    settings: {},
  },
  transform: (node) => node,
};
