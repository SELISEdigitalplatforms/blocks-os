import { tStatic } from "@seliseblocks/genesis-os";
import { NodeGuideActionDataActionV1 } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import type { WorkflowStore } from "@/modules/logic/workflow/store";

// Removed useWorkflowStore
import {
  resolveSchemaFields,
  buildEmptyFieldMapping,
} from "@/modules/logic/workflow/utils/resolve-schema-fields";
import { dataService } from "@/modules/logic/workflow/services/data.service";
import { authClientService } from "@/modules/logic/workflow/services/iam.service";
import {
  dataActionMode,
  dataActionRequestMode,
  dataActionRequestModePatch,
  DATA_ACTION_REQUEST_MODES,
  REST_METHODS,
  type DataActionMode,
  type DataActionRequestMode,
} from "@/modules/logic/workflow/utils/data-action-mode";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

const MODE_LABEL_KEYS: Record<DataActionRequestMode, string> = {
  graphql: "NODE_SCHEMA_ACTION_DATA_ACTION_V1.MODE_GRAPHQL",
  rest: "NODE_SCHEMA_ACTION_DATA_ACTION_V1.MODE_REST_API",
};

/** Hides a field unless the node is in `mode` (see `dataActionMode`). */
const unlessMode = (mode: DataActionMode) => (data: Record<string, unknown>) => dataActionMode(data) !== mode;

export const NodeSchemaActionDataActionV1: NodeSchemaDefinition = {
  guide: NodeGuideActionDataActionV1,
  schema: {
    type: "dataAction",
    category: "action",
    version: "v1",
    parameters: [
      {
        id: "authenticationType",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.AUTHENTICATION"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.SELECT_HOW_TO_AUTHENTICATE"); },
        key: "authenticationType",
        required: false,
        options: [
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.NONE"); }, value: "" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.CLIENT_CREDENTIAL"); }, value: "clientCredential" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.BLOCKS_AUTHENTICATION"); }, value: "blocksAuthentication" },
          // { label: "Trigger Node Cookie", value: "triggerNodeCookie" },
        ],
      },
      {
        id: "clientCredential",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.CLIENT_CREDENTIAL"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.SELECT_A_CLIENT_CREDENTIAL"); },
        key: "clientId",
        required: false,
        searchable: true,
        options: (_data, _config) => {
          return authClientService.clients
            .getClientCredentials()
            .then((res) =>
              res
                .filter((item) => item.isActive)
                .map((item) => ({
                  value: item.itemId,
                  label: item.name,
                })),
            );
        },
        dependsOn: {
          key: "authenticationType",
          value: "clientCredential",
          operator: "equals",
        },
      },
      {
        // Derived from requestMode and never saved itself, so opening an older node writes nothing.
        id: "dataMode",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.MODE"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.HOW_THE_NODE_TALKS"); },
        key: "dataMode",
        transient: true,
        defaultValue: (data: Record<string, unknown>) => dataActionRequestMode(data),
        options: DATA_ACTION_REQUEST_MODES.map((mode) => ({
          get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, MODE_LABEL_KEYS[mode]); },
          value: mode,
        })),
        onChange: (value: unknown) => dataActionRequestModePatch(value as DataActionRequestMode),
      },
      {
        // GraphQL only: on (the default) for a Raw Query, off for the Guided fields.
        id: "rawQueryMode",
        type: "switch",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.RAW_QUERY_MODE"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.ENTER_A_RAW_GRAPHQL"); },
        key: "rawQueryMode",
        hidden: (data: Record<string, unknown>) => dataActionMode(data) === "rest",
      },
      {
        id: "rawQuery",
        type: "graphql-code-editor",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.RAW_QUERY"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.ENTER_THE_RAW_GRAPHQL"); },
        key: "rawQuery",
        hidden: unlessMode("graphql"),
      },
      {
        id: "restMethod",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.METHOD"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.THE_HTTP_METHOD_AS"); },
        key: "restMethod",
        // Shown for nodes saved before REST mode, which have no restMethod; the server sends GET for them too.
        defaultValue: "GET",
        options: REST_METHODS.map((method) => ({ label: method, value: method })),
        hidden: unlessMode("rest"),
      },
      {
        id: "restPath",
        type: "rest-path",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.THE_PART_AFTER_THE"); },
        get placeholder() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_PLACEHOLDER"); },
        key: "restPath",
        hidden: unlessMode("rest"),
      },
      {
        id: "restQueryParams",
        type: "key-value-table",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.QUERY_PARAMETERS"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FOR_A_LIST_PAGENO"); },
        key: "restQueryParams",
        get keyLabel() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.NAME"); },
        get valueLabel() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.VALUE"); },
        defaultValue: {},
        hidden: unlessMode("rest"),
      },
      {
        id: "restBody",
        type: "json-code-editor",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.BODY"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.JSON_BODY_SENT_FOR"); },
        key: "restBody",
        // Hidden, not dependsOn: changing the method keeps the stored body.
        hidden: (data: Record<string, unknown>) =>
          dataActionMode(data) !== "rest" || String(data.restMethod ?? "GET").toUpperCase() === "GET",
      },
      {
        id: "collection",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.COLLECTION"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.SELECT_THE_DATA_COLLECTION"); },
        key: "collectionName_composite",
        required: true,
        searchable: true,
        options: (_data, _config) => {
          return dataService
            .getSchemaList({
              pageNo: 1,
              pageSize: 200,
              sortDescending: true,
              sortBy: "CreatedDate",
              keyword: "",
              schemaType: 1,
            })
            .then((res) =>
              res.data.items.map((item) => ({
                value: `${item.collectionName}:::${item.schemaName}:::${item.id}`,
                label: item.schemaName,
              })),
            );
        },
        onChange: (value: unknown, _data: unknown, config: { store?: WorkflowStore }) => {
          const parts = (value as string).split(":::");
          const collectionName = parts[0] || "";
          const schemaName = parts[1] || "";
          const schemaId = parts[2] || "";
          // Auto-populate schemaFields from collection schema
          if (schemaId) {
            dataService
              .getSchemaDetails(schemaId)
              .then(async (res) => {
                const fields = res.data.fields ?? [];
                const schemaFields = await resolveSchemaFields(fields);
                const fieldMapping = buildEmptyFieldMapping(schemaFields);

                const store = config?.store;
                if (!store) return;
                const selectedNode = store.getState().selectedNode;
                if (selectedNode) {
                  store.getState().updateNode(selectedNode.id, {
                    parameters: {
                      ...(selectedNode.parameters as Record<string, unknown>),
                      schemaFields,
                      getFields: [],
                      fieldMapping,
                    },
                  });
                }
              })
              .catch(() => {
                /* keep existing */
              });
          }

          return {
            collectionName_composite: value,
            collectionName,
            schemaName,
            filter: {},
            fieldMapping: {},
            getFields: [],
          };
        },
        hidden: unlessMode("guided"),
      },
      {
        id: "actionType",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.ACTION_TYPE"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.THE_TYPE_OF_DATA"); },
        key: "actionType",
        required: true,
        options: [
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.GET_DATA"); }, value: "getData" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.INSERT_DATA"); }, value: "insertData" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.UPDATE_DATA"); }, value: "updateData" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.DELETE_DATA"); }, value: "deleteData" },
        ],
        hidden: unlessMode("guided"),
      },
      {
        id: "filter",
        type: "key-value-pairs",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "common:FILTER"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.KEY_VALUE_FILTER_CONDITIONS"); },
        key: "filter",
        get keyLabel() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FIELD"); },
        get valueLabel() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.VALUE"); },
        get addButtonText() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.ADD_FILTER"); },
        dependsOn: {
          key: "actionType",
          value: "insertData",
          operator: "notEquals",
        },
        hidden: unlessMode("guided"),
      },
      {
        id: "fieldMapping",
        type: "schema-fields",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FIELD_MAPPING"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FIELD_VALUES_FOR_INSERT"); },
        key: "fieldMapping",
        hidden: (data: Record<string, unknown>) => {
          const actionType = data.actionType as string;
          return (
            dataActionMode(data) !== "guided" ||
            (actionType !== "insertData" && actionType !== "updateData")
          );
        },
      },
      {
        id: "getFields",
        type: "schema-field-picker",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FIELDS"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_DATA_ACTION_V1.FIELDS_TO_FETCH_FROM"); },
        key: "getFields",
        dependsOn: {
          key: "actionType",
          value: "getData",
          operator: "equals",
        },
        hidden: unlessMode("guided"),
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: {
      requestMode: "graphql",
      rawQueryMode: true,
      rawQuery: "",
      restMethod: "GET",
      restPath: "",
      restQueryParams: {},
      restBody: "",
      actionType: "getData",
      collectionName_composite: "",
      collectionName: "",
      schemaName: "",
      authenticationType: "",
      clientId: "",
      filter: {},
      fieldMapping: {},
      getFields: [],
      schemaFields: [],
    },
    settings: {},
  },
  // Nothing to stamp: the server resolves the gateway URL and the project from the run's context.
  transform: (node) => node,
};
