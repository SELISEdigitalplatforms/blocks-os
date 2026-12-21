import React from "react";
import { NodeGuideActionFunction } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import { ReadonlyDetails, SelectOption } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { tStatic } from "@seliseblocks/genesis-os";
import { renderRichText } from "@/modules/logic/lib/rich-text";
import {
  IDeployedFunction,
  loadDeployedFunctions,
} from "@/modules/logic/workflow/services/deployed-functions.service";
import { authClientService } from "@/modules/logic/workflow/services/iam.service";
import { functionStepWarningText } from "@/modules/logic/workflow/utils/function-step-warning-text";
import {
  functionIdOf,
  functionStepWarnings,
  routeParameterNames,
  routeValue,
} from "@/modules/logic/workflow/utils/function-step-warnings";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";

const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, `NODE_SCHEMA_ACTION_FUNCTION.${key}`, options);

const CODE_CLASS = "bg-muted px-1.5 py-0.5 rounded-md text-sm font-mono text-primary font-semibold";
const code = (text: string) => React.createElement("code", { className: CODE_CLASS }, text);

/** "Wait up to": the function runtime answers 504 after 120 s. */
export const DEFAULT_TIMEOUT_SECONDS = 60;
export const MAX_TIMEOUT_SECONDS = 120;

/** `authenticationType` value: the call sends a token of the chosen client (runs with no user). "" = the run's user. */
export const CLIENT_CREDENTIAL_AUTH = "clientCredential";

export const FUNCTION_METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"] as const;

const INPUT_JSON_PLACEHOLDER = `{
  "orderId": {{$json.orderId}},
  "email": "{{$json.customer.email}}",
  "source": "workflow"
}`;

/** The last list the picker loaded: the route select's default (the first route) is read from it without a request. */
let lastLoaded: IDeployedFunction[] = [];

const loadFunctions = (): Promise<IDeployedFunction[] | undefined> =>
  loadDeployedFunctions()
    .then((functions) => {
      lastLoaded = functions;
      return functions;
    })
    .catch(() => undefined);

/** Test hook. */
export const setLastLoadedFunctions = (functions: IDeployedFunction[]) => {
  lastLoaded = functions;
};

const visibilityLabel = (fn: IDeployedFunction) =>
  fn.needsSignedInCaller ? t("PRIVATE_SIGNED_IN_ONLY") : t("PUBLIC_ANYONE");

/** "Private — needs a token · GET /orders/:id, POST /orders": the badge text, then the routes the function declares. */
const optionDescription = (fn: IDeployedFunction) =>
  [visibilityLabel(fn), fn.routes.map((route) => `${route.method} ${route.path}`).join(", ")].filter(Boolean).join(" · ");

/** What the step needs to know about the picked function's visibility (shown even when nothing is wrong). */
const visibilityHint = (fn: IDeployedFunction): string => (fn.needsSignedInCaller ? t("HINT_PRIVATE") : t("HINT_PUBLIC"));

/**
 * The deployed functions as options. The function the step already uses stays in the list even when it is no longer
 * deployed (disabled, labelled), since SelectField clears a value it cannot find.
 */
export const buildFunctionOptions = (functions: readonly IDeployedFunction[] | undefined, savedId: string): SelectOption[] => {
  const options: SelectOption[] = (functions ?? []).map((fn) => ({
    value: fn.id,
    label: fn.name && fn.name !== fn.id ? `${fn.name} (${fn.id})` : fn.id,
    description: optionDescription(fn),
  }));
  if (functions?.length === 0) {
    options.push({ value: "", label: t("NO_DEPLOYED_FUNCTIONS"), disabled: true });
  }
  if (savedId && !options.some((option) => option.value === savedId)) {
    options.unshift({ value: savedId, label: t("NOT_DEPLOYED", { name: savedId }), disabled: true });
  }
  return options;
};

/** The routes of the picked function, or one "call by id" option when it declares none. */
export const buildRouteOptions = (functions: readonly IDeployedFunction[] | undefined, functionId: string): SelectOption[] => {
  const fn = functions?.find((candidate) => candidate.id === functionId);
  if (!fn || fn.routes.length === 0) return [{ value: "", label: t("CALL_BY_ID", { id: functionId || "…" }) }];
  return fn.routes.map((route) => ({ value: routeValue(route.method, route.path), label: `${route.method} ${route.path}` }));
};

const firstRoute = (functionId: string): string => {
  const route = lastLoaded.find((fn) => fn.id === functionId)?.routes[0];
  return route ? routeValue(route.method, route.path) : "";
};

/** The active client credentials as options (the server refuses an inactive one too). */
export const loadClientOptions = (): Promise<SelectOption[]> =>
  authClientService.clients
    .getClientCredentials()
    .then((clients) => clients.filter((client) => client.isActive).map((client) => ({ value: client.itemId, label: client.name })));

/** Why the "Wait up to" value cannot be used, or "" (empty = the default). The server refuses the same values. */
export const timeoutProblem = (value: unknown): string => {
  if (value === null || value === undefined || value === "") return "";
  const seconds = Number(value);
  return Number.isInteger(seconds) && seconds >= 1 && seconds <= MAX_TIMEOUT_SECONDS
    ? ""
    : t("WAIT_UP_TO_INVALID", { max: MAX_TIMEOUT_SECONDS });
};

/**
 * The text under the function picker; the workflow's triggers come from the editor's store. Warnings (and a bad wait
 * time) show as a warning; otherwise the picked function's Public / Private hint shows as plain text.
 */
export const buildWarningDetails = (
  functions: readonly IDeployedFunction[] | undefined,
  data: Record<string, unknown>,
  nodes: readonly WorkflowNode[],
): ReadonlyDetails => {
  // A client token goes on every run, so "a run without a user gets 401" does not apply.
  const warnings = functionStepWarnings(functionIdOf(data), functions, nodes).filter(
    (warning) => warning.kind !== "needsSignedInCaller" || data.authenticationType !== CLIENT_CREDENTIAL_AUTH,
  );
  const message = [functionStepWarningText(warnings), timeoutProblem(data.timeoutSeconds)]
    .filter(Boolean)
    .join(" ");
  if (message) return { fields: [], message, tone: "warning" };
  const picked = functions?.find((candidate) => candidate.id === functionIdOf(data));
  return picked?.canBeCalledOverHttp ? { fields: [], message: visibilityHint(picked) } : { fields: [] };
};

/** The workflow "function" step (v3): an HTTP call to a deployed function. v1/v2 steps are upgraded on load. */
export const NodeSchemaActionFunction: NodeSchemaDefinition = {
  guide: NodeGuideActionFunction,
  schema: {
    type: "function",
    category: "action",
    version: "v3",
    parameters: [
      {
        id: "functionId",
        type: "select",
        get label() { return t("FUNCTION"); },
        get info() { return t("FUNCTION_INFO"); },
        key: "functionId",
        get placeholder() { return t("SELECT_A_DEPLOYED_FUNCTION"); },
        required: true,
        searchable: true,
        // Deploys happen in another tab; coming back picks them up.
        refetchOnWindowFocus: true,
        options: (data) => loadFunctions().then((functions) => buildFunctionOptions(functions, functionIdOf(data))),
      },
      {
        id: "functionWarnings",
        type: "readonly-details",
        key: "functionWarnings",
        // Display only: nothing is saved on the node.
        transient: true,
        detailsDependencies: ["functionId", "timeoutSeconds", "authenticationType"],
        details: (data, config) =>
          loadFunctions().then((functions) =>
            buildWarningDetails(functions, data, Object.values(config.store.getState().nodesMap)),
          ),
      },
      {
        id: "route",
        type: "select",
        get label() { return t("ROUTE"); },
        get info() { return t("ROUTE_INFO"); },
        key: "route",
        optionsDependencies: ["functionId"],
        defaultValue: (data: Record<string, unknown>) => firstRoute(functionIdOf(data)),
        options: (data) => loadFunctions().then((functions) => buildRouteOptions(functions, functionIdOf(data))),
      },
      {
        id: "method",
        type: "select",
        get label() { return t("METHOD"); },
        get info() { return t("METHOD_INFO"); },
        key: "method",
        dependsOn: { key: "route", value: "" },
        options: FUNCTION_METHODS.map((method) => ({ label: method, value: method })),
      },
      {
        id: "pathParameters",
        type: "fixed-key-value-pairs",
        get label() { return t("PATH_VALUES"); },
        get info() { return t("PATH_VALUES_INFO"); },
        key: "pathParameters",
        dependsOn: { key: "route", value: "", operator: "notEquals" },
        fixedKeysDependencies: ["route"],
        fixedKeys: (data) => Promise.resolve(routeParameterNames(data.route)),
      },
      {
        id: "authenticationType",
        type: "select",
        get label() { return t("AUTHENTICATION"); },
        get info() { return t("AUTHENTICATION_INFO"); },
        key: "authenticationType",
        required: false,
        options: [
          { get label() { return t("RUN_USER"); }, value: "" },
          { get label() { return t("CLIENT_CREDENTIAL"); }, value: CLIENT_CREDENTIAL_AUTH },
        ],
      },
      {
        id: "clientCredential",
        type: "select",
        get label() { return t("CLIENT_CREDENTIAL"); },
        get info() { return t("CLIENT_CREDENTIAL_INFO"); },
        key: "clientId",
        required: true,
        searchable: true,
        options: () => loadClientOptions(),
        dependsOn: { key: "authenticationType", value: CLIENT_CREDENTIAL_AUTH, operator: "equals" },
      },
      {
        id: "queryParameters",
        type: "key-value-pairs",
        get label() { return t("QUERY"); },
        get info() { return t("QUERY_INFO"); },
        key: "queryParameters",
      },
      {
        id: "headers",
        type: "key-value-pairs",
        get label() { return t("HEADERS"); },
        get info() { return t("HEADERS_INFO"); },
        key: "headers",
      },
      {
        id: "inputMode",
        type: "select",
        get label() { return t("BODY"); },
        get info() { return t("BODY_INFO"); },
        key: "inputMode",
        options: [
          { get label() { return t("PREVIOUS_STEP_S_OUTPUT"); }, value: "item" },
          { get label() { return t("CUSTOM_JSON"); }, value: "expression" },
          { get label() { return t("NO_BODY"); }, value: "none" },
        ],
      },
      {
        id: "input-json-notes",
        type: "callout-accordion-display",
        key: "inputJsonNotes",
        // Display-only. Without this, switching the mode would cascade a `null` for this key
        // into the node's saved parameters (cascadeFieldResets writes every dependent field).
        transient: true,
        dependsOn: { key: "inputMode", value: "expression" },
        displayValue: () => ({
          title: t("HOW_TO_BUILD_THE"),
          description: React.createElement("span", null, ...renderRichText(t("WRITE_THE_JSON_THE"), [code, code, code, code, code])),
        }),
      },
      {
        id: "inputExpression",
        type: "json-code-editor",
        get label() { return t("INPUT_JSON"); },
        get info() { return t("THE_PAYLOAD_HANDED_TO"); },
        key: "inputExpression",
        placeholder: INPUT_JSON_PLACEHOLDER,
        height: 168,
        dependsOn: { key: "inputMode", value: "expression" },
      },
      {
        id: "timeoutSeconds",
        type: "number",
        get label() { return t("WAIT_UP_TO"); },
        get info() { return t("WAIT_UP_TO_INFO", { max: MAX_TIMEOUT_SECONDS }); },
        key: "timeoutSeconds",
        min: 1,
        max: MAX_TIMEOUT_SECONDS,
        step: 1,
        wholeNumber: true,
        commitOn: "blur",
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: {
      functionId: "",
      route: "",
      method: "POST",
      pathParameters: {},
      queryParameters: {},
      headers: {},
      inputMode: "item",
      inputExpression: "",
      timeoutSeconds: DEFAULT_TIMEOUT_SECONDS,
      authenticationType: "",
      clientId: "",
    },
    settings: {},
  },
  transform: (node) => node,
};
