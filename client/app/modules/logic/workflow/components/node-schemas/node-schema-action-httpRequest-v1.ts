import { NodeGuideActionHttpRequestV1 } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import { authClientService } from "@/modules/logic/workflow/services/iam.service";
import { tStatic } from "@seliseblocks/genesis-os";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

const label = (key: string) => tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, `NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.${key}`);

/** How the step sends `body`, saved as `bodyContentType`. The server reads any other value as `json`. */
export type HttpBodyContentType =
  | "json"
  | "text"
  | "xml"
  | "html"
  | "formUrlEncoded"
  | "multipart"
  | "binary"
  | "binaryBase64";

/** The body types in the order the select offers them, with their label keys. */
export const HTTP_BODY_CONTENT_TYPES: ReadonlyArray<{ value: HttpBodyContentType; labelKey: string }> = [
  { value: "json", labelKey: "BODY_TYPE_JSON" },
  { value: "text", labelKey: "BODY_TYPE_TEXT" },
  { value: "xml", labelKey: "BODY_TYPE_XML" },
  { value: "html", labelKey: "BODY_TYPE_HTML" },
  { value: "formUrlEncoded", labelKey: "BODY_TYPE_FORM_URL_ENCODED" },
  { value: "multipart", labelKey: "BODY_TYPE_MULTIPART" },
  { value: "binary", labelKey: "BODY_TYPE_BINARY_FILE" },
  { value: "binaryBase64", labelKey: "BODY_TYPE_BINARY_BASE64" },
];

/** The empty `body` for a body type: `{}` for form fields, `[]` for multipart parts, otherwise `""`. */
export const emptyHttpBody = (bodyContentType: unknown): string | Record<string, string> | [] => {
  if (bodyContentType === "formUrlEncoded") return {};
  if (bodyContentType === "multipart") return [];
  return "";
};

/**
 * The default of every `body` editor. They all edit the one `body` key and all reset when the body type
 * changes; sharing this function makes the reset value right whichever editor resets last (H12).
 */
const httpBodyDefault = (data: Record<string, unknown>) => emptyHttpBody(data.bodyContentType);

export const NodeSchemaActionHttpRequestV1: NodeSchemaDefinition = {
  guide: NodeGuideActionHttpRequestV1,
  schema: {
    type: "httpRequest",
    category: "action",
    version: "v1",
    parameters: [
      {
        id: "http-method",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.METHOD"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.THE_REQUEST_METHOD_TO"); },
        key: "httpMethod",
        required: true,
        options: [
          { label: "GET", value: "GET" },
          { label: "POST", value: "POST" },
          { label: "PUT", value: "PUT" },
          { label: "PATCH", value: "PATCH" },
          { label: "DELETE", value: "DELETE" },
        ],
      },
      {
        id: "url",
        type: "text",
        label: "URL",
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.THE_URL_TO_MAKE"); },
        key: "url",
      },
      {
        id: "haveQueryParameters",
        type: "switch",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.SEND_QUERY_PARAMETERS"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.WHETHER_THE_REQUEST_HAS"); },
        key: "haveQueryParameters",
      },
      {
        id: "queryParameters",
        type: "key-value-pairs",
        dependsOn: {
          key: "haveQueryParameters",
          value: true,
        },
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.QUERY_PARAMETERS"); },
        key: "queryParameters",
        defaultValue: {},
      },
      {
        id: "haveHeaders",
        type: "switch",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.SEND_HEADERS"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.WHETHER_THE_REQUEST_HAS_2"); },
        key: "haveHeaders",
      },
      {
        id: "headers",
        type: "key-value-pairs",
        dependsOn: {
          key: "haveHeaders",
          value: true,
        },
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.HEADER_PARAMETERS"); },
        key: "headers",
      },
      {
        id: "authenticationType",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.AUTHENTICATION"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.ATTACHES_A_BEARER_TOKEN"); },
        key: "authenticationType",
        required: false,
        options: [
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.NONE"); }, value: "" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.BLOCKS_AUTHENTICATION"); }, value: "blocksAuthentication" },
          { get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.CLIENT_CREDENTIAL"); }, value: "clientCredential" },
        ],
      },
      {
        id: "clientCredential",
        type: "select",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.CLIENT_CREDENTIAL"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.SELECT_A_CLIENT_CREDENTIAL"); },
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
        id: "haveBody",
        type: "switch",
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.SEND_BODY"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.WHETHER_THE_REQUEST_HAS_3"); },
        key: "havebody",
      },
      {
        id: "bodyContentType",
        type: "select",
        dependsOn: {
          key: "havebody",
          value: true,
        },
        options: HTTP_BODY_CONTENT_TYPES.map(({ value, labelKey }) => ({
          get label() { return label(labelKey); },
          value,
        })),
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.BODY_CONTENT_TYPE"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.CONTENT_TYPE_TO_USE"); },
        key: "bodyContentType",
        // JSON once Send Body is turned on; empty while it is off, so no body editor shows (the editors
        // depend on the body type only, and the form builder does not chain visibility).
        defaultValue: (data: Record<string, unknown>) => (data.havebody === true ? "json" : ""),
      },
      // One editor per body type, each shown only for its type, all bound to `body`.
      {
        id: "body",
        type: "json-code-editor",
        dependsOn: {
          key: "bodyContentType",
          value: "json",
        },
        get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.BODY"); },
        get info() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "NODE_SCHEMA_ACTION_HTTP_REQUEST_V1.JSON_BODY_SENT_WITH"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
      {
        id: "bodyText",
        type: "code-editor",
        // Plain text, XML and HTML all read well in the HTML mode, which shows no script diagnostics.
        language: "html",
        dependsOn: {
          key: "bodyContentType",
          value: ["text", "xml", "html"],
          operator: "in",
        },
        get label() { return label("BODY"); },
        get info() { return label("TEXT_BODY_INFO"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
      {
        id: "bodyForm",
        type: "key-value-pairs",
        dependsOn: {
          key: "bodyContentType",
          value: "formUrlEncoded",
        },
        get label() { return label("FORM_FIELDS"); },
        get info() { return label("FORM_BODY_INFO"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
      {
        id: "bodyMultipart",
        type: "key-type-value-pairs",
        dependsOn: {
          key: "bodyContentType",
          value: "multipart",
        },
        // A File value is a Storage file ID; the option's description is the value's hint.
        options: [
          { get label() { return label("PART_TYPE_TEXT"); }, value: "text" },
          {
            get label() { return label("PART_TYPE_FILE"); },
            value: "file",
            get description() { return label("FILE_ID_HINT"); },
          },
        ],
        get label() { return label("MULTIPART_PARTS"); },
        get info() { return label("MULTIPART_BODY_INFO"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
      {
        id: "bodyBinaryFile",
        type: "text",
        dependsOn: {
          key: "bodyContentType",
          value: "binary",
        },
        get label() { return label("FILE_ID"); },
        get info() { return label("BINARY_FILE_INFO"); },
        get placeholder() { return label("FILE_ID_HINT"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
      {
        id: "bodyBinaryBase64",
        type: "textarea",
        dependsOn: {
          key: "bodyContentType",
          value: "binaryBase64",
        },
        get label() { return label("BASE64_DATA"); },
        get info() { return label("BINARY_BASE64_INFO"); },
        key: "body",
        defaultValue: httpBodyDefault,
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: {
      httpMethod: "GET",
      url: "",
      haveQueryParameters: false,
      queryParameters: {},
      haveHeaders: false,
      headers: {},
      authenticationType: "",
      clientId: "",
      havebody: false,
      bodyContentType: "",
      body: "",
    },
    settings: {},
  },
  transform: (node) => {
    const parameters = { ...(node.parameters ?? {}) };
    if (!parameters.authenticationType && parameters.useBlocksAuthorization === true) {
      parameters.authenticationType = "blocksAuthentication";
    }
    return { ...node, parameters };
  },
};
