import { NodeSchemaTriggerWebhookV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-webhook-v1";
import { NodeSchemaTransformSetFieldV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-setfield-v1";
import { NodeSchemaTransformCodeV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-code-v1";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import { NodeSchemaActionAiAgentV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-aiAgent-v1";
import { NodeSchemaActionSendMailV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-sendMail-v1";
import { NodeSchemaActionHttpRequestV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-httpRequest-v1";
import { NodeSchemaTriggerEmailV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-email-v1";
import { NodeSchemaTriggerDataGatewayV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-dataGateway-v1";
import { NodeSchemaTriggerScheduleV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-schedule-v1";
import { NodeSchemaTriggerBlocksEventV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-blocksEvent-v2";
import { NodeSchemaTriggerErrorTriggerV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-errorTrigger-v2";
import { NodeSchemaTriggerManualV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-manual-v2";
import { NodeSchemaActionDataActionV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-dataAction-v1";
import { NodeSchemaActionFunction } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-function";
import { NodeSchemaLogicIfV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-logic-if-v1";
import { NodeSchemaActionProxy } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-proxy";
import { NodeSchemaLogicSwitchV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-logic-switch-v2";
import { NodeSchemaLogicFilterV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-logic-filter-v2";
import { NodeSchemaTransformSplitOutV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-splitOut-v2";
import { NodeSchemaTransformMergeV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-merge-v2";
import { NodeSchemaActionNotificationV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-notification-v2";
import { NodeSchemaTransformLimitV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-limit-v2";
import { NodeSchemaActionIamUserV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-iamUser-v2";

const V1_SCHEMAS: Record<string, NodeSchemaDefinition> = {
  triggerwebhookv1: NodeSchemaTriggerWebhookV1,
  triggeremailv1: NodeSchemaTriggerEmailV1,
  triggerdataGatewayv1: NodeSchemaTriggerDataGatewayV1,
  triggerschedulev1: NodeSchemaTriggerScheduleV1,
  actionagentv1: NodeSchemaActionAiAgentV1,
  transformsetfieldv1: NodeSchemaTransformSetFieldV1,
  transformcodev1: NodeSchemaTransformCodeV1,
  actionsendMailv1: NodeSchemaActionSendMailV1,
  actionhttpRequestv1: NodeSchemaActionHttpRequestV1,
  actiondataActionv1: NodeSchemaActionDataActionV1,
  actionfunctionv1: NodeSchemaActionFunction,
  actionproxyv1: NodeSchemaActionProxy,
  logicifv1: NodeSchemaLogicIfV1,
};

/**
 * Keyed by `${category}${type}${version}`. v2 only means the node owns its handle, so every v2 key points
 * at the same schema object as its v1 key.
 */
export const NodeSchemasDefinition: Record<string, NodeSchemaDefinition> = {
  ...V1_SCHEMAS,
  ...Object.fromEntries(
    Object.entries(V1_SCHEMAS).map(([key, schema]) => [`${key.slice(0, -2)}v2`, schema]),
  ),
  // New types start at v2 (they own their handle from the start) and have no v1.
  logicswitchv2: NodeSchemaLogicSwitchV2,
  logicfilterv2: NodeSchemaLogicFilterV2,
  transformsplitOutv2: NodeSchemaTransformSplitOutV2,
  transformmergev2: NodeSchemaTransformMergeV2,
  actionnotificationv2: NodeSchemaActionNotificationV2,
  transformlimitv2: NodeSchemaTransformLimitV2,
  triggerblocksEventv2: NodeSchemaTriggerBlocksEventV2,
  triggererrorTriggerv2: NodeSchemaTriggerErrorTriggerV2,
  triggermanualv2: NodeSchemaTriggerManualV2,
  actioniamUserv2: NodeSchemaActionIamUserV2,
  // v3: the step calls the function over HTTP (Function App); v1/v2 steps load through the same schema.
  actionfunctionv3: NodeSchemaActionFunction,
};
