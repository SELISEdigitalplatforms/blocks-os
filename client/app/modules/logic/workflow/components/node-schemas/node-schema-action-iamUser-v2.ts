import { tStatic } from "@seliseblocks/genesis-os";
import { NodeGuideActionIamUserV2 } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import type {
  JsonFieldGroup,
  JsonFieldRow,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { buildJsonFieldsPayload } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/json-fields-payload";
import { authClientService, iamService } from "@/modules/logic/workflow/services/iam.service";
import {
  IAM_USER_AUTHENTICATION_TYPES,
  IAM_USER_OPERATIONS,
  type IamUserAuthenticationType,
  type IamUserOperation,
} from "@/modules/logic/workflow/utils/iam-user-parameters";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";
const PREFIX = "NODE_SCHEMA_ACTION_IAM_USER_V2";

const text = (key: string, values?: Record<string, string>) =>
  tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, `${PREFIX}.${key}`, values);

const AUTHENTICATION_LABEL_KEYS: Record<IamUserAuthenticationType, string> = {
  clientCredential: "CLIENT_CREDENTIAL",
  blocksAuthentication: "BLOCKS_AUTHENTICATION",
};

const OPERATION_LABEL_KEYS: Record<IamUserOperation, string> = {
  getUsers: "GET_USERS",
  getUser: "GET_USER",
  createUser: "CREATE_USER",
  updateUser: "UPDATE_USER",
  activateUser: "ACTIVATE_USER",
  deactivateUser: "DEACTIVATE_USER",
  assignRoles: "ASSIGN_ROLES",
  revokeAccess: "REVOKE_ACCESS",
};

const textRow = (key: string, extra: Partial<JsonFieldRow> = {}): JsonFieldRow => ({
  key,
  kind: "text",
  defaultValue: "",
  ...extra,
});

/** A list of text, edited as chips (type and press Enter); `fx` takes an expression for the whole list. */
const listRow = (key: string, extra: Partial<JsonFieldRow> = {}): JsonFieldRow => ({
  key,
  kind: "list",
  defaultValue: [],
  ...extra,
});

const boolRow = (key: string, info: string): JsonFieldRow => ({ key, kind: "bool", defaultValue: true, info });

const userIdRow = () => textRow("userId", { required: true });

const organizationRow = () => textRow("organizationId", { info: text("ORGANIZATION_ID_INFO") });

const rolesRow = (required: boolean) => listRow("roles", { required, info: text("ROLES_INFO") });

const permissionsRow = () => listRow("permissions", { optional: true, info: text("PERMISSIONS_INFO") });

/** Update: a blank text row keeps the current value. */
const updateTextRow = (key: string, optional: boolean) =>
  textRow(key, { optional, info: text("UPDATE_TEXT_INFO") });

/**
 * The Fields block's rows for an operation: IAM's own request for it, key for key. `userId` (Get User)
 * and `itemId` (Update User) also name the user in the request URL, and Get User's `organizationId` goes
 * in its query. `context.isMultiOrgEnabled` comes from the organization settings: anything but `false`
 * (not loaded yet, failed, or true) marks Create's organization required.
 */
export const iamUserRows = (
  data: Record<string, unknown>,
  context: Record<string, unknown>,
): Array<JsonFieldRow | JsonFieldGroup> => {
  switch (data.operation) {
    case "createUser":
      return [
        textRow("organizationId", {
          required: context.isMultiOrgEnabled !== false,
          info: text("ORGANIZATION_ID_CREATE_INFO"),
        }),
        textRow("email", { required: true }),
        textRow("firstName"),
        textRow("lastName"),
        textRow("userName", { optional: true }),
        textRow("phoneNumber", { optional: true }),
        textRow("language", { optional: true }),
        rolesRow(false),
        permissionsRow(),
        boolRow("sendMail", text("SEND_MAIL_INFO")),
        boolRow("notifyUser", text("NOTIFY_USER_CREATE_INFO")),
      ];
    case "updateUser":
      return [
        textRow("itemId", { required: true, info: text("ITEM_ID_INFO") }),
        organizationRow(),
        updateTextRow("firstName", false),
        updateTextRow("lastName", true),
        updateTextRow("phoneNumber", true),
        updateTextRow("language", true),
      ];
    case "activateUser":
      return [userIdRow(), textRow("reason", { required: true, info: text("REASON_INFO") })];
    case "deactivateUser":
      return [userIdRow()];
    case "getUser":
      return [userIdRow(), organizationRow()];
    case "assignRoles":
      return [
        userIdRow(),
        organizationRow(),
        // IAM replaces the user's roles with exactly these.
        rolesRow(true),
        permissionsRow(),
        boolRow("notifyUser", text("NOTIFY_USER_ASSIGN_INFO")),
      ];
    case "revokeAccess":
      return [userIdRow(), organizationRow(), boolRow("notifyUser", text("NOTIFY_USER_REVOKE_INFO"))];
    case "getUsers":
      return [
        {
          group: "filter",
          rows: [
            textRow("name"),
            textRow("email"),
            listRow("accountStates", { info: text("ACCOUNT_STATES_INFO") }),
            listRow("roles", { info: text("ROLES_INFO") }),
            listRow("organizationIds", { info: text("ORGANIZATION_IDS_INFO") }),
          ],
        },
        { key: "page", kind: "int", defaultValue: 0, info: text("PAGE_INFO") },
        { key: "pageSize", kind: "int", defaultValue: 10, info: text("PAGE_SIZE_INFO") },
        // IAM pages users by this sort; sent as it is (newest first by default).
        {
          group: "sort",
          rows: [
            textRow("property", { defaultValue: "CreatedDate", info: text("SORT_PROPERTY_INFO") }),
            { key: "isDescending", kind: "bool", defaultValue: true, info: text("SORT_DESCENDING_INFO") },
          ],
        },
      ];
    default:
      // An unknown saved operation shows no rows; the server fails the node.
      return [];
  }
};

/** The payload of a fresh operation: every key of its IAM request at its default. */
export const iamUserPayload = (operation: unknown): string =>
  buildJsonFieldsPayload(iamUserRows({ operation }, {}), {});

/**
 * Defaults of the whole node. No base URL: the server takes IAM's address from its own configuration and
 * ignores any `apiBaseUrl` an older editor saved on the node.
 */
const iamUserDefaults = (): Record<string, unknown> => ({
  authenticationType: "clientCredential",
  clientId: "",
  operation: "getUsers",
  payload: iamUserPayload("getUsers"),
});

/** The organization settings for the Create marker; a failed read leaves `{}` (treated as multi-org). */
const loadOrganizationSettings = (): Promise<Record<string, unknown>> =>
  iamService.getOrganizationConfig().then((config) => ({ isMultiOrgEnabled: config?.isMultiOrgEnabled }));

export const NodeSchemaActionIamUserV2: NodeSchemaDefinition = {
  guide: NodeGuideActionIamUserV2,
  schema: {
    type: "iamUser",
    category: "action",
    version: "v2",
    parameters: [
      {
        id: "authenticationType",
        type: "select",
        get label() {
          return text("AUTHENTICATION");
        },
        get info() {
          return text("AUTHENTICATION_INFO");
        },
        key: "authenticationType",
        required: true,
        defaultValue: "clientCredential",
        // No "None": every IAM request carries a token.
        options: IAM_USER_AUTHENTICATION_TYPES.map((value) => ({
          value,
          get label() {
            return text(AUTHENTICATION_LABEL_KEYS[value]);
          },
        })),
      },
      {
        id: "clientId",
        type: "searchable-select",
        get label() {
          return text("CLIENT_CREDENTIAL");
        },
        get info() {
          return text("CLIENT_CREDENTIAL_INFO");
        },
        key: "clientId",
        required: true,
        defaultValue: "",
        options: () =>
          authClientService.clients.getClientCredentials().then((res) =>
            res
              .filter((item) => item.isActive)
              .map((item) => ({
                value: item.itemId,
                label: item.name,
              })),
          ),
        unmatchedLabel: (value) => text("NOT_FOUND_OR_INACTIVE", { value }),
        dependsOn: {
          key: "authenticationType",
          value: "clientCredential",
          operator: "equals",
        },
      },
      {
        id: "operation",
        type: "select",
        get label() {
          return text("OPERATION");
        },
        get info() {
          return text("OPERATION_INFO");
        },
        key: "operation",
        required: true,
        defaultValue: "getUsers",
        options: IAM_USER_OPERATIONS.map((value) => ({
          value,
          get label() {
            return text(OPERATION_LABEL_KEYS[value]);
          },
        })),
        // A new operation starts from its own request, every key at its default.
        onChange: (value) => ({ payload: iamUserPayload(value) }),
      },
      {
        id: "fields",
        type: "json-fields",
        get label() {
          return text("FIELDS");
        },
        key: "payload",
        rows: iamUserRows,
        rowsContext: loadOrganizationSettings,
      },
    ],
    settings: [],
  },
  defaults: {
    // Built on read: the rows' info text is translated, so nothing runs at import.
    get parameters() {
      return iamUserDefaults();
    },
    settings: {},
  },
  transform: (node) => node,
};
