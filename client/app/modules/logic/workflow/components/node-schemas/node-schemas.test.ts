import { beforeEach, describe, expect, it, vi } from "vitest";

// ── Service mocks ────────────────────────────────────────────────────────
// Schema `options`/`onChange`/`fixedKeys` resolve data through these services.
// Mock them so the schemas can be exercised without an HTTP client.
const {
  getAgents,
  fetchEmailConfigs,
  fetchEmailTemplates,
  fetchBlocksLanguages,
  getSchemaList,
  getSchemaDetails,
  getClientCredentials,
  getOrganizations,
  getRoles,
  getPermissions,
  getOrganizationConfig,
  getProxies,
  getProxy,
} = vi.hoisted(() => ({
  getAgents: vi.fn(),
  fetchEmailConfigs: vi.fn(),
  fetchEmailTemplates: vi.fn(),
  fetchBlocksLanguages: vi.fn(),
  getSchemaList: vi.fn(),
  getSchemaDetails: vi.fn(),
  getClientCredentials: vi.fn(),
  getOrganizations: vi.fn(),
  getRoles: vi.fn(),
  getPermissions: vi.fn(),
  getOrganizationConfig: vi.fn(),
  getProxies: vi.fn(),
  getProxy: vi.fn(),
}));

vi.mock("@/modules/logic/workflow/services/agent.service", () => ({
  agentService: { getAgents },
}));
vi.mock("@/modules/logic/workflow/services/email.services", () => ({
  emailService: { fetchEmailConfigs, fetchEmailTemplates },
}));
vi.mock("@/modules/logic/workflow/services/language.manager.service", () => ({
  languageManagerService: { fetchBlocksLanguages },
}));
vi.mock("@/modules/logic/workflow/services/data.service", () => ({
  dataService: { getSchemaList, getSchemaDetails },
}));
vi.mock("@/modules/logic/workflow/services/iam.service", () => ({
  authClientService: { clients: { getClientCredentials } },
  iamService: { getOrganizations, getRoles, getPermissions, getOrganizationConfig },
}));
vi.mock("@/modules/logic/proxy/services/proxy.service", () => ({
  proxyService: { getAll: getProxies, get: getProxy },
}));

import { useProjectStore } from "@seliseblocks/genesis-os";
import { NodeSchemasDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schemas";
import { NodeSchemaTriggerWebhookV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-webhook-v1";
import { NodeSchemaTriggerEmailV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-email-v1";
import { NodeSchemaTriggerDataGatewayV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-trigger-dataGateway-v1";
import { NodeSchemaActionAiAgentV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-aiAgent-v1";
import { NodeSchemaActionSendMailV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-sendMail-v1";
import {
  HTTP_BODY_CONTENT_TYPES,
  NodeSchemaActionHttpRequestV1,
  emptyHttpBody,
} from "@/modules/logic/workflow/components/node-schemas/node-schema-action-httpRequest-v1";
import { cascadeFieldResets, isDependencySatisfied } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/dependency-resolver";
import type { FieldSchema } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { NodeSchemaActionDataActionV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-action-dataAction-v1";
import {
  NodeSchemaActionProxy,
  buildProxyRouteDetails,
  clearProxyDetailCache,
} from "@/modules/logic/workflow/components/node-schemas/node-schema-action-proxy";
import { NodeSchemaTransformSetFieldV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-setfield-v1";
import { NodeSchemaTransformCodeV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-transform-code-v1";
import { NodeSchemaLogicIfV1 } from "@/modules/logic/workflow/components/node-schemas/node-schema-logic-if-v1";
import { NodeSchemaLogicFilterV2 } from "@/modules/logic/workflow/components/node-schemas/node-schema-logic-filter-v2";
import { NodeGuideLogicFilterV2, NodeGuideActionIamUserV2 } from "@/modules/logic/workflow/components/node-guides";
import {
  NodeSchemaActionIamUserV2,
  iamUserPayload,
  iamUserRows,
} from "@/modules/logic/workflow/components/node-schemas/node-schema-action-iamUser-v2";
import { NodeDefinitions } from "@/modules/logic/workflow/components/node-library-panel/node-definitions";
import { createElement, isValidElement } from "react";
import { render, screen } from "@testing-library/react";
import { stripTransientKeys } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/transient-filter";

type AnyRec = Record<string, unknown>;
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const field = (schema: { schema: { parameters: any[]; settings: any[] } }, key: string) =>
  [...schema.schema.parameters, ...schema.schema.settings].find((f) => f.key === key);
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const fieldById = (schema: { schema: { parameters: any[]; settings: any[] } }, id: string) =>
  [...schema.schema.parameters, ...schema.schema.settings].find((f) => f.id === id);

beforeEach(() => {
  vi.clearAllMocks();
  (useProjectStore as unknown as { setState: (s: AnyRec) => void }).setState({
    selectedProject: {
      tenantId: "tenant-1",
      tenantSlug: "slug-1",
      projectKey: "pk-1",
    },
  });
});

describe("NodeSchemasDefinition registry", () => {
  it("registers every node schema by composite key", () => {
    expect(Object.keys(NodeSchemasDefinition)).toEqual(
      expect.arrayContaining([
        "triggerwebhookv1",
        "triggeremailv1",
        "triggerdataGatewayv1",
        "triggerschedulev1",
        "actionagentv1",
        "transformsetfieldv1",
        "transformcodev1",
        "actionsendMailv1",
        "actionhttpRequestv1",
        "actiondataActionv1",
        "actionproxyv1",
        "logicifv1",
      ]),
    );
  });

  it("registers a v2 key for every node type, pointing at the same schema as v1", () => {
    const v1Keys = Object.keys(NodeSchemasDefinition).filter((key) => key.endsWith("v1"));
    expect(v1Keys).toHaveLength(13);
    for (const v1Key of v1Keys) {
      const v2Key = `${v1Key.slice(0, -2)}v2`;
      expect(NodeSchemasDefinition[v2Key]).toBe(NodeSchemasDefinition[v1Key]);
    }
    // 13 v1 keys, their 13 v2 aliases, logicswitchv2, logicfilterv2, transformsplitOutv2, transformmergev2,
    // triggerblocksEventv2, transformlimitv2, actionnotificationv2, triggererrorTriggerv2, actioniamUserv2 and
    // triggermanualv2 (new types start at v2 with no v1), and actionfunctionv3 (the function step's HTTP version).
    expect(Object.keys(NodeSchemasDefinition)).toHaveLength(37);
    expect(NodeSchemasDefinition.triggermanualv1).toBeUndefined();
    expect(NodeSchemasDefinition.actioniamUserv2).toBe(NodeSchemaActionIamUserV2);
    expect(NodeSchemasDefinition.actioniamUserv1).toBeUndefined();
    expect(NodeSchemasDefinition.logicfilterv2).toBe(NodeSchemaLogicFilterV2);
    expect(NodeSchemasDefinition.logicfilterv1).toBeUndefined();
    expect(NodeSchemasDefinition.triggerblocksEventv1).toBeUndefined();
    expect(NodeSchemasDefinition.triggererrorTriggerv1).toBeUndefined();
    expect(NodeSchemasDefinition.transformlimitv1).toBeUndefined();
    expect(NodeSchemasDefinition.actionnotificationv1).toBeUndefined();
    expect(NodeSchemasDefinition.transformmergev1).toBeUndefined();
    expect(NodeSchemasDefinition.transformsplitOutv1).toBeUndefined();
    expect(NodeSchemasDefinition.logicswitchv1).toBeUndefined();
  });

  it("each definition carries a schema, defaults and transform", () => {
    for (const def of Object.values(NodeSchemasDefinition)) {
      expect(def.schema.type).toBeTruthy();
      expect(def.schema.category).toBeTruthy();
      expect(def.defaults).toBeDefined();
      expect(typeof def.transform).toBe("function");
    }
  });
});

describe("logic/if v1", () => {
  it("transform returns a shallow clone", () => {
    const node = { id: "n1", parameters: { conditionType: "or" } } as never;
    expect(NodeSchemaLogicIfV1.transform?.(node)).toEqual(node);
  });
});

describe("http request v1", () => {
  it("transform is a passthrough clone", () => {
    const node = { id: "n1", parameters: {} } as never;
    expect(NodeSchemaActionHttpRequestV1.transform?.(node)).toEqual(node);
  });

  it("exposes dependent fields for query/header/body toggles", () => {
    expect(field(NodeSchemaActionHttpRequestV1, "queryParameters").dependsOn).toEqual({
      key: "haveQueryParameters",
      value: true,
    });
    expect(field(NodeSchemaActionHttpRequestV1, "body").dependsOn).toEqual({
      key: "bodyContentType",
      value: "json",
    });
  });

  it("offers Blocks Authentication and Client Credential, defaulting to no extra auth", () => {
    const authType = field(NodeSchemaActionHttpRequestV1, "authenticationType");
    const values = (authType.options as { value: string }[]).map((option) => option.value);
    expect(values).toEqual(
      expect.arrayContaining(["blocksAuthentication", "clientCredential"]),
    );
    expect(NodeSchemaActionHttpRequestV1.defaults?.parameters?.authenticationType).toBe("");
    expect(field(NodeSchemaActionHttpRequestV1, "clientId").dependsOn).toEqual({
      key: "authenticationType",
      value: "clientCredential",
      operator: "equals",
    });
  });

  it("transform maps legacy useBlocksAuthorization true to blocksAuthentication", () => {
    const node = { id: "n1", parameters: { useBlocksAuthorization: true } } as never;
    const out = NodeSchemaActionHttpRequestV1.transform?.(node) as AnyRec;
    expect((out.parameters as AnyRec).authenticationType).toBe("blocksAuthentication");
  });

  it("transform does not overwrite an existing authenticationType", () => {
    const node = {
      id: "n1",
      parameters: { authenticationType: "clientCredential", useBlocksAuthorization: true },
    } as never;
    const out = NodeSchemaActionHttpRequestV1.transform?.(node) as AnyRec;
    expect((out.parameters as AnyRec).authenticationType).toBe("clientCredential");
  });

  const httpFields = () => NodeSchemaActionHttpRequestV1.schema.parameters as FieldSchema[];
  const bodyEditors = () => httpFields().filter((f) => f.key === "body");

  it("H1: offers the eight body types in order, defaulting to JSON", () => {
    const select = field(NodeSchemaActionHttpRequestV1, "bodyContentType");
    expect((select.options as { value: string }[]).map((option) => option.value)).toEqual([
      "json", "text", "xml", "html", "formUrlEncoded", "multipart", "binary", "binaryBase64",
    ]);
    expect((select.options as { label: string }[]).map((option) => option.label)).toEqual([
      "JSON", "Text", "XML", "HTML", "Form URL-encoded", "Multipart form-data", "Binary file", "Binary base64",
    ]);
    expect(select.defaultValue({ havebody: true })).toBe("json");
    expect(select.defaultValue({ havebody: false })).toBe("");
    expect(HTTP_BODY_CONTENT_TYPES.map((type) => type.value)).toEqual(
      (select.options as { value: string }[]).map((option) => option.value),
    );
  });

  it("H2: shows exactly one editor per body type, every one bound to body", () => {
    const editors = bodyEditors();
    expect(editors.map((f) => [f.id, f.type])).toEqual([
      ["body", "json-code-editor"],
      ["bodyText", "code-editor"],
      ["bodyForm", "key-value-pairs"],
      ["bodyMultipart", "key-type-value-pairs"],
      ["bodyBinaryFile", "text"],
      ["bodyBinaryBase64", "textarea"],
    ]);
    for (const type of HTTP_BODY_CONTENT_TYPES) {
      const shown = editors.filter((f) => isDependencySatisfied(f, { havebody: true, bodyContentType: type.value }));
      expect(shown, type.value).toHaveLength(1);
    }
    const shownFor = (bodyContentType: string) =>
      editors.find((f) => isDependencySatisfied(f, { bodyContentType }))?.id;
    expect(shownFor("json")).toBe("body");
    expect(shownFor("xml")).toBe("bodyText");
    expect(shownFor("formUrlEncoded")).toBe("bodyForm");
    expect(shownFor("multipart")).toBe("bodyMultipart");
    expect(shownFor("binary")).toBe("bodyBinaryFile");
    expect(shownFor("binaryBase64")).toBe("bodyBinaryBase64");
    expect(fieldById(NodeSchemaActionHttpRequestV1, "bodyText").language).toBe("html");
  });

  it("H2/H4: the body type select is shown only with Send Body on", () => {
    const select = field(NodeSchemaActionHttpRequestV1, "bodyContentType");
    expect(isDependencySatisfied(select, { havebody: true })).toBe(true);
    expect(isDependencySatisfied(select, { havebody: false })).toBe(false);
  });

  it("multipart rows are Text or File, and a File value hints at a Storage file ID", () => {
    const multipart = fieldById(NodeSchemaActionHttpRequestV1, "bodyMultipart");
    expect(multipart.options).toEqual([
      { label: "Text", value: "text" },
      { label: "File", value: "file", description: "Storage file ID, e.g. {{$json.files[0].fileId}}" },
    ]);
    expect(fieldById(NodeSchemaActionHttpRequestV1, "bodyBinaryFile").placeholder).toBe(
      "Storage file ID, e.g. {{$json.files[0].fileId}}",
    );
    expect(fieldById(NodeSchemaActionHttpRequestV1, "bodyBinaryFile").info).toBe(
      "The Storage file sent as the whole body. To set the content type, add a Content-Type header.",
    );
  });

  it("C16: every field's label, info, placeholder and option label comes from an English key", () => {
    const keyLike = /^NODE_SCHEMA_/;
    for (const f of httpFields()) {
      for (const text of [f.label, f.info, f.placeholder]) {
        if (text !== undefined) expect(text, f.id).not.toMatch(keyLike);
      }
      if (Array.isArray(f.options)) {
        for (const option of f.options) expect(option.label, f.id).toBeTruthy();
      }
    }
    expect(field(NodeSchemaActionHttpRequestV1, "havebody").label).toBe("Send Body");
    expect(fieldById(NodeSchemaActionHttpRequestV1, "bodyText").info).toMatch(/filled in as plain text/);
  });

  it("lists only active client credentials", async () => {
    getClientCredentials.mockResolvedValueOnce([
      { itemId: "c1", name: "Active", isActive: true },
      { itemId: "c2", name: "Off", isActive: false },
    ]);
    const loader = field(NodeSchemaActionHttpRequestV1, "clientId").options;
    await expect(loader({}, {})).resolves.toEqual([{ value: "c1", label: "Active" }]);
  });

  it("emptyHttpBody gives each type's empty value", () => {
    expect(emptyHttpBody("formUrlEncoded")).toEqual({});
    expect(emptyHttpBody("multipart")).toEqual([]);
    for (const type of ["json", "text", "xml", "html", "binary", "binaryBase64", "", undefined, "other"]) {
      expect(emptyHttpBody(type)).toBe("");
    }
  });

  it.each([
    ["formUrlEncoded", {}],
    ["multipart", []],
    ["text", ""],
    ["binaryBase64", ""],
    ["json", ""],
  ])("H12: changing the body type to %s resets body to its empty value, whatever the editor order", (type, empty) => {
    const before = { havebody: true, bodyContentType: type, body: { q: "1" } };
    const forward = cascadeFieldResets(httpFields(), "bodyContentType", before);
    const reversed = cascadeFieldResets([...httpFields()].reverse(), "bodyContentType", before);
    expect(forward.body).toEqual(empty);
    expect(reversed.body).toEqual(empty);
  });

  it("Layout 4: with Send Body off no body editor is shown, for a new node or after turning it off", () => {
    const fresh = { ...NodeSchemaActionHttpRequestV1.defaults.parameters };
    expect(bodyEditors().filter((f) => isDependencySatisfied(f, fresh))).toHaveLength(0);

    const off = cascadeFieldResets(httpFields(), "havebody", {
      havebody: false,
      bodyContentType: "multipart",
      body: [{ key: "a", type: "text", value: "1" }],
    });
    expect(off.bodyContentType).toBe("");
    expect(off.body).toBe("");
    expect(bodyEditors().filter((f) => isDependencySatisfied(f, off))).toHaveLength(0);
  });

  it("H12: turning Send Body on starts with a JSON body type and an empty body", () => {
    const out = cascadeFieldResets(httpFields(), "havebody", { havebody: true, bodyContentType: null, body: [{ key: "a" }] });
    expect(out.bodyContentType).toBe("json");
    expect(out.body).toBe("");
  });

});

describe("transform set-field v1", () => {
  it("transform is a passthrough", () => {
    const node = { id: "n", parameters: { mode: "json" } } as never;
    expect(NodeSchemaTransformSetFieldV1.transform?.(node)).toEqual(node);
  });

  it("has no continue-on-error setting (the engine never reads it)", () => {
    expect(field(NodeSchemaTransformSetFieldV1, "settings.continueOnError")).toBeUndefined();
  });
});

describe("ai agent v1", () => {
  it("options maps agents into composite value/label pairs", async () => {
    getAgents.mockResolvedValue({
      agents: [{ id: "a1", widget_id: "w1", name: "Agent One" }],
    });
    const opts = field(NodeSchemaActionAiAgentV1, "agent").options;
    const result = await opts({}, { tenantId: "pk-1" });
    expect(getAgents).toHaveBeenCalledWith({
      limit: 100,
      offset: 0,
    });
    expect(result).toEqual([{ value: "a1_w1_pk-1", label: "Agent One" }]);
  });

  it("options rejects when the service fails", async () => {
    getAgents.mockRejectedValue(new Error("boom"));
    const opts = field(NodeSchemaActionAiAgentV1, "agent").options;
    await expect(opts({}, { tenantId: "pk-1" })).rejects.toThrow("boom");
  });

  it("onChange splits the composite agent value", () => {
    const onChange = field(NodeSchemaActionAiAgentV1, "agent").onChange;
    expect(onChange("a1_w1_pk-1")).toEqual({
      agent: "a1_w1_pk-1",
      AgentId: "a1",
      WidgetId: "w1",
    });
  });

  it("saves no agents API base: the server reads it from its own configuration", () => {
    const node = { id: "n", parameters: { input: "hi" } } as never;
    const out = NodeSchemaActionAiAgentV1.transform?.(node) as AnyRec;
    expect(out.parameters as AnyRec).not.toHaveProperty("ApiBaseUrl");
    expect(NodeSchemaActionAiAgentV1.defaults.parameters).not.toHaveProperty("ApiBaseUrl");
  });
});

describe("email trigger v1", () => {
  const mailboxConfig = { tenantId: "pk-1" };

  it("options returns only inbound mailboxes from the slim Gets payload", async () => {
    fetchEmailConfigs.mockResolvedValue([
      { itemId: "m1", name: "Inbox", isInbound: true, isDefault: true, provider: 0 },
      { itemId: "m2", name: "Outbox", isInbound: false, isDefault: false, provider: 0 },
      { itemId: "", name: "Broken", isInbound: true, isDefault: false, provider: 1 },
    ]);
    const opts = field(NodeSchemaTriggerEmailV1, "mailbox_composite").options;
    const result = await opts({}, mailboxConfig);
    expect(result).toEqual([{ value: "m1_pk-1", label: "Inbox" }]);
  });

  it("options falls back to itemId when name is missing", async () => {
    fetchEmailConfigs.mockResolvedValue([
      { itemId: "m3", name: "", isInbound: true, isDefault: false, provider: 1 },
    ]);
    const opts = field(NodeSchemaTriggerEmailV1, "mailbox_composite").options;
    const result = await opts({}, mailboxConfig);
    expect(result).toEqual([{ value: "m3_pk-1", label: "m3" }]);
  });

  it("options rejects on failure", async () => {
    fetchEmailConfigs.mockRejectedValue(new Error("nope"));
    const opts = field(NodeSchemaTriggerEmailV1, "mailbox_composite").options;
    await expect(opts({}, mailboxConfig)).rejects.toThrow("nope");
  });

  it("onChange stores the mailbox itemId", () => {
    const onChange = field(NodeSchemaTriggerEmailV1, "mailbox_composite").onChange;
    expect(onChange("m1_pk_with_underscores", {}, mailboxConfig)).toEqual({
      mailbox_composite: "m1_pk_with_underscores",
      mailServerConfigurationId: "m1",
    });
  });

  it("transform is a passthrough", () => {
    const node = { id: "n", parameters: {} } as never;
    expect(NodeSchemaTriggerEmailV1.transform?.(node)).toBe(node);
  });

  it("exposes a testSubject parameter for test-mode matching", () => {
    expect(field(NodeSchemaTriggerEmailV1, "testSubject")).toMatchObject({
      key: "testSubject",
      type: "text",
      required: false,
    });
    expect(NodeSchemaTriggerEmailV1.defaults.parameters.testSubject).toBe("");
  });
});

describe("send mail v1", () => {
  it("template options resolve from cached templates", async () => {
    fetchEmailTemplates.mockResolvedValue({
      templates: [{ name: "Welcome", templateBody: "Hi {{name}}" }],
      totalCount: 1,
    });
    const opts = field(NodeSchemaActionSendMailV1, "EmailTemplate").options;
    const result = await opts({}, { tenantId: "cache-pk" });
    expect(result).toEqual([{ label: "Welcome", value: "Welcome_cache-pk" }]);
  });

  it("template options return [] when there are no templates", async () => {
    fetchEmailTemplates.mockResolvedValue({ templates: [], totalCount: 0 });
    const opts = field(NodeSchemaActionSendMailV1, "EmailTemplate").options;
    // fresh project key to bypass the module-level cache
    expect(await opts({}, { tenantId: "empty-pk" })).toEqual([]);
  });

  it("template onChange splits the template name", () => {
    const onChange = field(NodeSchemaActionSendMailV1, "EmailTemplate").onChange;
    expect(onChange("Welcome_pk-1")).toEqual({
      EmailTemplate: "Welcome_pk-1",
      Template: "Welcome",
    });
  });

  it("language options map languages", async () => {
    fetchBlocksLanguages.mockResolvedValue([{ languageName: "English", languageCode: "en" }]);
    const opts = field(NodeSchemaActionSendMailV1, "Language").options;
    expect(await opts({}, { tenantId: "pk-1" })).toEqual([{ label: "English", value: "en" }]);
  });

  it("language options return [] when none exist", async () => {
    fetchBlocksLanguages.mockResolvedValue([]);
    const opts = field(NodeSchemaActionSendMailV1, "Language").options;
    expect(await opts({}, { tenantId: "pk-1" })).toEqual([]);
  });

  it("body fixedKeys return [] when no template is selected", async () => {
    const f = field(NodeSchemaActionSendMailV1, "BodyDataContext");
    expect(await f.fixedKeys({}, { tenantId: "pk-1" })).toEqual([]);
  });

  it("body fixedKeys extract keys from the matched template", async () => {
    fetchEmailTemplates.mockResolvedValue({
      templates: [{ name: "Promo", templateBody: "Hi {{first}} {{last}}" }],
      totalCount: 1,
    });
    const f = field(NodeSchemaActionSendMailV1, "BodyDataContext");
    const keys = await f.fixedKeys({ EmailTemplate: "Promo_body-pk" }, { tenantId: "body-pk" });
    expect(Array.isArray(keys)).toBe(true);
  });

  it("has an Attachments field of type expression-list", () => {
    const f = field(NodeSchemaActionSendMailV1, "Attachments");
    expect(f).toBeDefined();
    expect(f.type).toBe("expression-list");
    expect(f.required).toBeFalsy();
  });

  it("defaults Attachments to an empty array", () => {
    expect(NodeSchemaActionSendMailV1.defaults.parameters.Attachments).toEqual([]);
  });
});

describe("webhook trigger v1", () => {
  const urlConfig = { tenantId: "pk", workflowId: "wf", nodeId: "nd", executionMode: 0 };

  it("shows the HTTP method as fixed POST text, not a select", () => {
    const f = fieldById(NodeSchemaTriggerWebhookV1, "http-method");
    expect(f.type).toBe("display");
    expect(f.transient).toBe(true);
    expect(f.key).not.toBe("httpMethod");
    expect((f.displayValue as () => string)()).toBe("POST");
  });

  it("keeps a saved httpMethod untouched on load", () => {
    const node = { id: "n", parameters: { httpMethod: "GET", authorizationMode: "" } } as never;
    const out = NodeSchemaTriggerWebhookV1.transform?.(node) as unknown as {
      parameters: Record<string, unknown>;
    };
    expect(out.parameters.httpMethod).toBe("GET");
  });

  it("labels the header-based URL and the deprecated path URL", () => {
    expect(fieldById(NodeSchemaTriggerWebhookV1, "webhook-url").label).toBe("Webhook URL");
    expect(fieldById(NodeSchemaTriggerWebhookV1, "webhook-url-deprecated").label).toBe(
      "Deprecated Webhook URL",
    );
  });

  it("displayValue builds the production URL without project key", () => {
    const f = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url");
    const url = f.displayValue({ executionMode: 1 }, urlConfig);
    expect(url).toMatch(/\/logic\/v4\/Workflow\/webhook\/wf\/nd$/);
    expect(url).not.toContain("/pk/");
  });

  it("displayValue builds the test URL without project key and falls back to config mode", () => {
    const f = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url");
    const url = f.displayValue({}, urlConfig);
    expect(url).toMatch(/\/logic\/v4\/Workflow\/webhook-test\/wf\/nd$/);
    expect(url).not.toContain("/pk/");
  });

  it("deprecated displayValue builds the production URL with project key", () => {
    const f = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url-deprecated");
    const url = f.displayValue({ executionMode: 1 }, urlConfig);
    expect(url).toMatch(/\/logic\/v4\/Workflow\/webhook\/pk\/wf\/nd$/);
  });

  it("deprecated displayValue builds the test URL with project key and falls back to config mode", () => {
    const f = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url-deprecated");
    const url = f.displayValue({}, urlConfig);
    expect(url).toMatch(/\/logic\/v4\/Workflow\/webhook-test\/pk\/wf\/nd$/);
  });

  it("puts the URL on the project's public API host, never the console origin", () => {
    (useProjectStore as unknown as { setState: (s: AnyRec) => void }).setState({
      selectedProject: { tenantId: "pk", customDomain: "app.acme.com" },
    });
    const f = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url");
    expect(f.displayValue({ executionMode: 1 }, urlConfig)).toBe(
      "https://blocksapi.acme.com/logic/v4/Workflow/webhook/wf/nd",
    );
    const d = fieldById(NodeSchemaTriggerWebhookV1, "webhook-url-deprecated");
    expect(d.displayValue({}, urlConfig)).toBe(
      "https://blocksapi.acme.com/logic/v4/Workflow/webhook-test/pk/wf/nd",
    );
  });

  it("transform sets the path from the node id", () => {
    const node = { id: "node-9", parameters: { httpMethod: "POST" } } as never;
    const out = NodeSchemaTriggerWebhookV1.transform?.(node) as AnyRec;
    expect((out.parameters as AnyRec).path).toBe("node-9");
  });

  it("transform echoes authorizationMode for the backend (defaults to RolesOnly)", () => {
    const rolesOnly = NodeSchemaTriggerWebhookV1.transform?.({
      id: "n",
      parameters: { httpMethod: "POST", authorizationMode: "RolesOnly" },
    } as never) as AnyRec;
    expect((rolesOnly.parameters as AnyRec).authorizationMode).toBe("RolesOnly");

    const permissionsOnly = NodeSchemaTriggerWebhookV1.transform?.({
      id: "n",
      parameters: { httpMethod: "POST", authorizationMode: "PermissionsOnly" },
    } as never) as AnyRec;
    expect((permissionsOnly.parameters as AnyRec).authorizationMode).toBe("PermissionsOnly");

    const both = NodeSchemaTriggerWebhookV1.transform?.({
      id: "n",
      parameters: { httpMethod: "POST", authorizationMode: "RolesAndPermissions" },
    } as never) as AnyRec;
    expect((both.parameters as AnyRec).authorizationMode).toBe("RolesAndPermissions");

    // Missing authorizationMode falls back to RolesOnly for backend parity.
    const fallback = NodeSchemaTriggerWebhookV1.transform?.({
      id: "n",
      parameters: { httpMethod: "POST" },
    } as never) as AnyRec;
    expect((fallback.parameters as AnyRec).authorizationMode).toBe("RolesOnly");
  });

  // Skipped: these tests were written against an older schema that wrapped
  // authorization in a nested `parameters.authorization.{roles,permissions,
  // organizationId,isRolePermission,matchType}` object. The current schema
  // uses flat `parameters.{roles,permissions,organizationId,authorizationMode}`.
  // See node-schema-trigger-webhook-v1.ts.
  it.skip("transform translates isRolePermission into matchType for the wire format", () => {
    const base = { id: "n", parameters: { httpMethod: "POST" } } as never;
    const allOut = NodeSchemaTriggerWebhookV1.transform?.({
      ...base,
      parameters: {
        httpMethod: "POST",
        authorization: {
          isRolePermission: true,
          roles: { operator: "all", items: ["clouduser"] },
        },
      },
    } as never) as AnyRec;
    expect((allOut.parameters as AnyRec).authorization.matchType).toBe("all");
    expect(((allOut.parameters as AnyRec).authorization as AnyRec).roles.items).toEqual([
      "clouduser",
    ]);

    const anyOut = NodeSchemaTriggerWebhookV1.transform?.({
      ...base,
      parameters: {
        httpMethod: "POST",
        authorization: { isRolePermission: false },
      },
    } as never) as AnyRec;
    expect((anyOut.parameters as AnyRec).authorization.matchType).toBe("any");

    // Omitted isRolePermission defaults to "all"
    const missingOut = NodeSchemaTriggerWebhookV1.transform?.({
      ...base,
      parameters: { httpMethod: "POST", authorization: {} },
    } as never) as AnyRec;
    expect((missingOut.parameters as AnyRec).authorization.matchType).toBe("all");
  });

  it.skip("exposes the Blocks Authorization auth option", () => {
    const authField = field(NodeSchemaTriggerWebhookV1, "authType");
    const values = (authField.options as { value: string }[]).map((o) => o.value);
    expect(values).toEqual(
      expect.arrayContaining(["none", "blocksAccessToken", "blocksAuthorization"]),
    );
  });

  it("organization options prepend None and Default, then map itemId", async () => {
    getOrganizations.mockResolvedValue({
      organizations: [
        { itemId: "org-1", name: "Acme" },
        { itemId: "org-2", name: "Globex" },
      ],
    });
    const opts = field(NodeSchemaTriggerWebhookV1, "organizationId").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    const result = await opts({}, { tenantId: "pk" });
    expect(result).toEqual([
      { value: "", label: "None" },
      { value: "default", label: "Default" },
      { value: "org-1", label: "Acme" },
      { value: "org-2", label: "Globex" },
    ]);
  });

  it("organization options are None only when organizations is null", async () => {
    getOrganizations.mockResolvedValue({
      organizations: null,
      totalCount: 0,
      isSuccess: false,
      errors: { multi_org_disabled: "Multi-organization mode is disabled." },
    });
    const opts = field(NodeSchemaTriggerWebhookV1, "organizationId").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    expect(await opts({}, { tenantId: "pk" })).toEqual([{ value: "", label: "None" }]);
  });

  it("organization options are None only when organizations is empty", async () => {
    getOrganizations.mockResolvedValue({
      organizations: [],
      totalCount: 0,
      isSuccess: true,
    });
    const opts = field(NodeSchemaTriggerWebhookV1, "organizationId").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    expect(await opts({}, { tenantId: "pk" })).toEqual([{ value: "", label: "None" }]);
  });

  it("organization options are None only when getOrganizations rejects", async () => {
    getOrganizations.mockRejectedValue(new Error("network"));
    const opts = field(NodeSchemaTriggerWebhookV1, "organizationId").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    expect(await opts({}, { tenantId: "pk" })).toEqual([{ value: "", label: "None" }]);
  });

  it.skip("roles options call getRoles with the selected organization", async () => {
    getRoles.mockResolvedValue([{ itemId: "r1", name: "clouduser" }]);
    const opts = field(NodeSchemaTriggerWebhookV1, "authorization.roles").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    const result = await opts({ authorization: { organizationId: "acme" } }, { tenantId: "pk" });
    expect(getRoles).toHaveBeenCalledWith({ organizationId: "acme" });
    expect(result).toEqual([{ value: "clouduser", label: "clouduser" }]);
  });

  it.skip("permissions options call getPermissions with selected roles", async () => {
    getPermissions.mockResolvedValue([{ itemId: "p1", name: "Change User Password" }]);
    const opts = field(NodeSchemaTriggerWebhookV1, "authorization.permissions").options as (
      data: AnyRec,
      config: AnyRec,
    ) => Promise<{ value: string; label: string }[]>;
    const result = await opts(
      { authorization: { roles: { items: ["cloudadmin"] } } },
      { tenantId: "pk-1" },
    );
    expect(getPermissions).toHaveBeenCalledWith({
      roles: ["cloudadmin"],
    });
    expect(result).toEqual([{ value: "Change User Password", label: "Change User Password" }]);
  });

  it("defaults organizationId to empty (None)", () => {
    expect(NodeSchemaTriggerWebhookV1.defaults.parameters.organizationId).toBe("");
  });

  // A saved node carries authorizationMode "RolesOnly" (see transform), which satisfies the
  // Roles/Permissions dependsOn even when auth is off, so `hidden` must gate them on authType.
  it.each(["roles", "permissions"])("%s is hidden unless authType is blocksAuthorization", (key) => {
    const f = field(NodeSchemaTriggerWebhookV1, key);
    expect(f.hidden({ authType: "none", authorizationMode: "RolesOrPermissions" })).toBe(true);
    expect(f.hidden({ authType: "blocksAuthentication", authorizationMode: "RolesOrPermissions" })).toBe(
      true,
    );
    expect(f.hidden({ authType: "blocksAuthorization", authorizationMode: "RolesOrPermissions" })).toBe(
      false,
    );
  });
});

describe("data gateway trigger v1", () => {
  it("collection options map schema list into composite values", async () => {
    getSchemaList.mockResolvedValue({
      data: {
        items: [{ collectionName: "col", schemaName: "Sch", id: "id1" }],
      },
    });
    const opts = field(NodeSchemaTriggerDataGatewayV1, "collectionName_composite").options;
    expect(await opts({}, { tenantId: "pk-1" })).toEqual([
      { value: "col:::Sch:::id1", label: "Sch" },
    ]);
  });

  it("collection onChange splits parts", () => {
    const onChange = field(NodeSchemaTriggerDataGatewayV1, "collectionName_composite").onChange;
    expect(onChange("col:::Sch:::id1")).toEqual({
      collectionName_composite: "col:::Sch:::id1",
      collectionName: "col",
      schemaName: "Sch",
    });
  });

  it("execution-notes displayValue returns a titled React node", () => {
    const f = field(NodeSchemaTriggerDataGatewayV1, "executionNotes");
    const value = f.displayValue() as { title: string };
    expect(value.title).toBe("Notes of editor execution");
  });

  it("output displayValue interpolates the selected operation and collection", () => {
    const f = field(NodeSchemaTriggerDataGatewayV1, "output");
    const out = f.displayValue({
      operation: "Inserted",
      collectionName: "col",
      schemaName: "Sch",
    }) as string;
    expect(out).toContain('"Operation": "Inserted"');
    expect(out).toContain('"CollectionName": "col"');
  });
});

describe("data action v1", () => {
  it("puts authentication first, then the mode select and the Raw Query switch, and defaults new nodes to Raw Query (H1)", () => {
    expect(NodeSchemaActionDataActionV1.schema.parameters.map((param) => param.key)).toEqual([
      "authenticationType",
      "clientId",
      "dataMode",
      "rawQueryMode",
      "rawQuery",
      "restMethod",
      "restPath",
      "restQueryParams",
      "restBody",
      "collectionName_composite",
      "actionType",
      "filter",
      "fieldMapping",
      "getFields",
    ]);
    expect(NodeSchemaActionDataActionV1.defaults.parameters).toMatchObject({
      requestMode: "graphql",
      rawQueryMode: true,
      rawQuery: "",
      restMethod: "GET",
      restPath: "",
      restQueryParams: {},
      restBody: "",
      actionType: "getData",
    });
    expect("dataMode" in NodeSchemaActionDataActionV1.defaults.parameters).toBe(false);
  });

  it("shows the raw query editor only in Raw Query mode", () => {
    const rawQuery = field(NodeSchemaActionDataActionV1, "rawQuery");
    expect(rawQuery.type).toBe("graphql-code-editor");
    expect(rawQuery.dependsOn).toBeUndefined();
    expect(rawQuery.hidden({ requestMode: "graphql", rawQueryMode: true })).toBe(false);
    expect(rawQuery.hidden({ rawQueryMode: true })).toBe(false);
    expect(rawQuery.hidden({ requestMode: "rest", rawQueryMode: true })).toBe(true);
    expect(rawQuery.hidden({ rawQueryMode: false })).toBe(true);
  });

  describe("mode select", () => {
    const mode = () => field(NodeSchemaActionDataActionV1, "dataMode");
    const options = () => mode().options as { label: string; value: string }[];

    it("is a transient select derived from the stored parameters", () => {
      expect(mode().type).toBe("select");
      expect(mode().transient).toBe(true);
      expect(mode().label).toBe("Mode");
      expect(mode().info).toBe("How the node talks to the Data gateway.");
      expect(mode().defaultValue(NodeSchemaActionDataActionV1.defaults.parameters)).toBe("graphql");
      expect(mode().defaultValue({ requestMode: "rest", rawQueryMode: true })).toBe("rest");
      expect(mode().defaultValue({ rawQueryMode: false, actionType: "deleteData" })).toBe("graphql");
      expect(mode().defaultValue({})).toBe("graphql");
    });

    it("offers exactly GraphQL and REST API (H1, C1)", () => {
      expect(options().map((o) => o.label)).toEqual(["GraphQL", "REST API"]);
      expect(options().map((o) => o.value)).toEqual(["graphql", "rest"]);
    });

    it("stores requestMode and turns the Raw Query switch on, never dataMode (H2)", () => {
      expect(mode().onChange("rest", {}, {})).toEqual({ requestMode: "rest", rawQueryMode: true });
      expect(mode().onChange("graphql", {}, {})).toEqual({ requestMode: "graphql", rawQueryMode: true });
    });
  });

  it("the Raw Query switch shows for GraphQL only", () => {
    const sw = field(NodeSchemaActionDataActionV1, "rawQueryMode");
    expect(sw.type).toBe("switch");
    expect(sw.label).toBe("Raw Query Mode");
    expect(sw.hidden({ requestMode: "graphql", rawQueryMode: true })).toBe(false);
    expect(sw.hidden({ rawQueryMode: false })).toBe(false);
    expect(sw.hidden({ requestMode: "rest", rawQueryMode: true })).toBe(true);
  });

  describe("visibility by mode (H2, H3)", () => {
    const hidden = (key: string, data: AnyRec) => {
      const f = field(NodeSchemaActionDataActionV1, key);
      return typeof f.hidden === "function" ? f.hidden(data) : false;
    };
    const rest = { requestMode: "rest", rawQueryMode: true, restMethod: "GET", actionType: "insertData" };
    const graphql = { requestMode: "graphql", rawQueryMode: true, actionType: "insertData" };
    const guided = { rawQueryMode: false, actionType: "insertData" };
    const guidedKeys = ["collectionName_composite", "actionType", "filter", "fieldMapping", "getFields"];

    it("REST shows Method, Path and Query Parameters and hides Raw Query and the guided fields", () => {
      for (const key of ["restMethod", "restPath", "restQueryParams", "authenticationType"]) {
        expect(hidden(key, rest)).toBe(false);
      }
      for (const key of ["rawQuery", ...guidedKeys]) expect(hidden(key, rest)).toBe(true);
    });

    it("Raw Query and Guided hide every REST field", () => {
      for (const key of ["restMethod", "restPath", "restQueryParams", "restBody"]) {
        expect(hidden(key, graphql)).toBe(true);
        expect(hidden(key, guided)).toBe(true);
      }
    });

    it("Guided keeps its fields under their existing rules", () => {
      for (const key of guidedKeys) expect(hidden(key, guided)).toBe(false);
      expect(hidden("fieldMapping", { rawQueryMode: false, actionType: "getData" })).toBe(true);
      expect(field(NodeSchemaActionDataActionV1, "filter").dependsOn).toEqual({
        key: "actionType",
        value: "insertData",
        operator: "notEquals",
      });
    });

    it("shows Body for every method but GET, without depending on the method (so a change keeps it)", () => {
      const body = field(NodeSchemaActionDataActionV1, "restBody");
      expect(body.type).toBe("json-code-editor");
      expect(body.dependsOn).toBeUndefined();
      expect(body.hidden({ ...rest, restMethod: "GET" })).toBe(true);
      expect(body.hidden({ requestMode: "rest", rawQueryMode: true })).toBe(true);
      for (const method of ["POST", "PATCH", "PUT", "DELETE", "post"]) {
        expect(body.hidden({ ...rest, restMethod: method })).toBe(false);
      }
    });
  });

  it("REST fields use the expected field types with literal method tokens", () => {
    const method = field(NodeSchemaActionDataActionV1, "restMethod");
    expect(method.type).toBe("select");
    expect(method.label).toBe("Method");
    expect(method.options).toEqual(["GET", "POST", "PATCH", "PUT", "DELETE"].map((m) => ({ label: m, value: m })));

    const path = field(NodeSchemaActionDataActionV1, "restPath");
    expect(path.type).toBe("rest-path");
    expect(path.label).toBe("Path");
    expect(path.placeholder).toBe("EntityName");
    // Entity names are typed, not loaded.
    expect(path.options).toBeUndefined();

    const params = field(NodeSchemaActionDataActionV1, "restQueryParams");
    expect(params.type).toBe("key-value-table");
    expect(params.label).toBe("Query Parameters");
    expect(params.keyLabel).toBe("Name");
    expect(params.valueLabel).toBe("Value");
    expect(params.defaultValue).toEqual({});
    expect(params.info).toContain("hardDelete=true deletes permanently");
  });

  it("hides collection and action fields in raw query mode", () => {
    expect(
      field(NodeSchemaActionDataActionV1, "collectionName_composite").hidden({
        rawQueryMode: true,
      }),
    ).toBe(true);
    expect(
      field(NodeSchemaActionDataActionV1, "actionType").hidden({
        rawQueryMode: true,
      }),
    ).toBe(true);
    expect(
      field(NodeSchemaActionDataActionV1, "filter").hidden({
        rawQueryMode: true,
      }),
    ).toBe(true);
    expect(
      field(NodeSchemaActionDataActionV1, "fieldMapping").hidden({
        rawQueryMode: true,
        actionType: "updateData",
      }),
    ).toBe(true);
    expect(
      field(NodeSchemaActionDataActionV1, "getFields").hidden({
        rawQueryMode: true,
      }),
    ).toBe(true);
  });

  it("keeps collection and action fields available in legacy mode", () => {
    expect(
      field(NodeSchemaActionDataActionV1, "collectionName_composite").hidden({
        rawQueryMode: false,
      }),
    ).toBe(false);
    expect(
      field(NodeSchemaActionDataActionV1, "actionType").hidden({
        rawQueryMode: false,
      }),
    ).toBe(false);
    expect(
      field(NodeSchemaActionDataActionV1, "filter").hidden({
        rawQueryMode: false,
      }),
    ).toBe(false);
    expect(
      field(NodeSchemaActionDataActionV1, "getFields").hidden({
        rawQueryMode: false,
      }),
    ).toBe(false);
  });

  it("collection options map schema list", async () => {
    getSchemaList.mockResolvedValue({
      data: { items: [{ collectionName: "c", schemaName: "S", id: "i" }] },
    });
    const opts = field(NodeSchemaActionDataActionV1, "collectionName_composite").options;
    expect(await opts({}, { tenantId: "pk-1" })).toEqual([{ value: "c:::S:::i", label: "S" }]);
  });

  it("collection onChange returns base fields without a store", () => {
    const onChange = field(NodeSchemaActionDataActionV1, "collectionName_composite").onChange;
    const result = onChange("c:::S:::", {}, {});
    expect(result).toMatchObject({
      collectionName: "c",
      schemaName: "S",
    });
    expect("projectShortKey" in result).toBe(false);
    // No schema id present, so getSchemaDetails is not called.
    expect(getSchemaDetails).not.toHaveBeenCalled();
  });

  it("collection onChange auto-populates fields via the store", async () => {
    getSchemaDetails.mockResolvedValue({ data: { fields: [] } });
    const updateNode = vi.fn();
    const selectedNode = { id: "sn", parameters: {} };
    const store = {
      getState: () => ({ selectedNode, updateNode }),
    };
    const onChange = field(NodeSchemaActionDataActionV1, "collectionName_composite").onChange;
    onChange("c:::S:::schema-1", {}, { store });
    await vi.waitFor(() => expect(getSchemaDetails).toHaveBeenCalled());
    await vi.waitFor(() => expect(updateNode).toHaveBeenCalledWith("sn", expect.any(Object)));
  });

  it("collection onChange swallows schema detail errors", async () => {
    getSchemaDetails.mockRejectedValue(new Error("fail"));
    const store = { getState: () => ({ selectedNode: null, updateNode: vi.fn() }) };
    const onChange = field(NodeSchemaActionDataActionV1, "collectionName_composite").onChange;
    expect(() => onChange("c:::S:::schema-1", {}, { store })).not.toThrow();
    await vi.waitFor(() => expect(getSchemaDetails).toHaveBeenCalled());
  });

  it("client credential options return only active clients", async () => {
    getClientCredentials.mockResolvedValue([
      { itemId: "cc1", name: "Active", isActive: true },
      { itemId: "cc2", name: "Inactive", isActive: false },
    ]);
    const opts = field(NodeSchemaActionDataActionV1, "clientId").options;
    expect(await opts({}, { tenantId: "pk-1" })).toEqual([
      { value: "cc1", label: "Active" },
    ]);
  });

  it("offers no authentication, Blocks Authentication, and keeps the credential dropdown on Client Credential", () => {
    const authType = field(NodeSchemaActionDataActionV1, "authenticationType");
    const values = (authType.options as { value: string }[]).map((option) => option.value);
    expect(values).toEqual(
      expect.arrayContaining(["", "clientCredential", "blocksAuthentication"]),
    );
    expect(field(NodeSchemaActionDataActionV1, "clientId").dependsOn).toEqual({
      key: "authenticationType",
      value: "clientCredential",
      operator: "equals",
    });
  });

  it("fieldMapping hidden hides for non insert/update action types", () => {
    const f = field(NodeSchemaActionDataActionV1, "fieldMapping");
    expect(f.hidden({ actionType: "getData" })).toBe(true);
    expect(f.hidden({ actionType: "insertData" })).toBe(false);
    expect(f.hidden({ actionType: "updateData" })).toBe(false);
  });

  it("transform stamps neither slug nor api base (the server owns both)", () => {
    const node = { id: "n", parameters: {} } as never;
    expect(NodeSchemaActionDataActionV1.transform?.(node)).toBe(node);
    const defaults = NodeSchemaActionDataActionV1.defaults.parameters as AnyRec;
    expect("apiBaseUrl" in defaults).toBe(false);
    expect("projectShortKey" in defaults).toBe(false);
  });
});

describe("action proxy v1", () => {
  beforeEach(() => clearProxyDetailCache());

  it("loads only active proxies through the current list filter", async () => {
    getProxies.mockResolvedValue({
      items: [
        {
          id: "p1",
          slug: "stripe",
          name: "Stripe",
        },
      ],
      totalCount: 1,
    });

    const opts = field(NodeSchemaActionProxy, "proxy_composite").options;
    expect(await opts({}, {})).toEqual([{ value: "p1:::stripe", label: "Stripe" }]);
    expect(getProxies).toHaveBeenCalledWith({ isActive: true });
  });

  it("route options fall back to the base path when a proxy has no route allowlist", async () => {
    getProxy.mockResolvedValue({
      id: "p1",
      slug: "stripe",
      name: "Stripe",
      methods: ["GET", "POST"],
      routes: [],
    });

    const opts = field(NodeSchemaActionProxy, "route_composite").options;
    expect(await opts({ proxyId: "p1" }, {})).toEqual([
      { value: "GET:::", label: "GET /" },
      { value: "POST:::", label: "POST /" },
    ]);
    expect(getProxy).toHaveBeenCalledWith("p1");
  });

  describe("endpoint configuration panel", () => {
    const route = (overrides: Record<string, unknown> = {}) => ({
      method: "GET",
      path: "orders/{id}",
      upstreamPath: null,
      headers: null,
      query: null,
      bodyMerge: null,
      responseMode: null,
      responseInclude: null,
      ...overrides,
    });

    const proxy = (overrides: Record<string, unknown> = {}) =>
      ({
        id: "p1",
        slug: "vendor",
        name: "Vendor",
        upstreamUrl: "https://api.vendor.test/v1/",
        methods: ["GET", "POST"],
        headers: [{ key: "Authorization", value: "{{$VAR.vendor-key}}" }],
        query: [{ key: "api_key", value: "abc" }],
        bodyMerge: [{ key: "tenant", value: "acme" }],
        methodConfigs: [],
        routes: [route(), route({ method: "POST", path: "orders" })],
        responseMode: "all",
        responseInclude: [],
        ...overrides,
      }) as never;

    type Details = ReturnType<typeof buildProxyRouteDetails>;
    const entry = (details: Details, id: string) =>
      details.fields.find((candidate) => candidate.field.id === `routeConfig-${id}`);
    const valueOf = (details: Details, id: string) => entry(details, id)?.value;

    it("is a transient read-only panel right after Endpoint, shown once an endpoint is picked", () => {
      const params = NodeSchemaActionProxy.schema.parameters;
      const index = params.findIndex((p) => p.key === "routeConfig");
      expect(params[index - 1].key).toBe("route_composite");
      expect(params[index]).toMatchObject({
        type: "readonly-details",
        transient: true,
        dependsOn: { key: "route_composite", value: "", operator: "notEquals" },
        detailsDependencies: ["proxyId", "routeMethod", "routePath"],
      });
    });

    it("shows a GET endpoint's settings as one form field each, with no body fields", () => {
      const details = buildProxyRouteDetails(proxy(), "GET", "orders/{id}");

      expect(entry(details, "method")?.field.type).toBe("text");
      expect(valueOf(details, "method")).toBe("GET");
      expect(entry(details, "upstream")?.field).toMatchObject({ type: "text", copyable: true });
      expect(valueOf(details, "upstream")).toBe("https://api.vendor.test/v1/orders/{id}");
      expect(entry(details, "access")?.field).toMatchObject({ type: "radio", label: "Authentication" });
      expect(valueOf(details, "access")).toBe("blocksToken");
      expect(entry(details, "headers")?.field.type).toBe("key-value-pairs");
      expect(valueOf(details, "headers")).toEqual({ Authorization: "{{$VAR.vendor-key}}" });
      // Query params and body fields live on the node's own fields, locked there.
      expect(entry(details, "query")).toBeUndefined();
      expect(entry(details, "bodyMerge")).toBeUndefined();
      expect(entry(details, "responseSelect")?.field.type).toBe("switch");
      expect(valueOf(details, "responseSelect")).toBe(false);
      expect(entry(details, "responseInclude")).toBeUndefined();
      expect(details.link).toBeUndefined();
    });

    it("gives every field a unique, prefixed id", () => {
      const details = buildProxyRouteDetails(proxy(), "POST", "orders");
      const ids = details.fields.map((candidate) => candidate.field.id);
      expect(new Set(ids).size).toBe(ids.length);
      expect(ids.every((id) => id.startsWith("routeConfig-"))).toBe(true);
    });

    it("locks the config's query params and body fields onto the node's own fields", async () => {
      getProxy.mockResolvedValue(proxy());
      const get = { proxyId: "p1", routeMethod: "GET", routePath: "orders/{id}" };
      const post = { proxyId: "p1", routeMethod: "POST", routePath: "orders" };
      const locked = (key: string, data: Record<string, unknown>) =>
        field(NodeSchemaActionProxy, key).locked(data, {});

      expect(await locked("haveQuery", get)).toBe(true);
      expect(await locked("queryParams", get)).toEqual({ api_key: "abc" });
      expect(await locked("havebody", post)).toBe(true);
      expect(await locked("body", post)).toEqual({ tenant: "acme" });
      // No body on a GET, and nothing for an endpoint that is gone.
      expect(await locked("body", get)).toEqual({});
      expect(await locked("havebody", { ...post, routePath: "gone" })).toBe(false);
      expect(await locked("queryParams", { ...get, proxyId: "" })).toEqual({});

      for (const key of ["haveQuery", "queryParams", "havebody", "body"]) {
        expect(field(NodeSchemaActionProxy, key).lockedDependencies).toEqual([
          "proxyId",
          "routeMethod",
          "routePath",
        ]);
      }
    });

    it("leaves the switches free when the config adds no query or body", async () => {
      getProxy.mockResolvedValue(proxy({ query: [], bodyMerge: [] }));
      const post = { proxyId: "p1", routeMethod: "POST", routePath: "orders" };

      expect(await field(NodeSchemaActionProxy, "haveQuery").locked(post, {})).toBe(false);
      expect(await field(NodeSchemaActionProxy, "havebody").locked(post, {})).toBe(false);
    });

    it("shows an endpoint header replacing the connection's, and the endpoint's own response shape", () => {
      const details = buildProxyRouteDetails(
        proxy({
          routes: [
            route({
              upstreamPath: "v2/orders/{id}",
              headers: [{ key: "authorization", value: "Bearer other" }],
              responseMode: "select",
              responseInclude: ["data.id", "items[].name"],
            }),
          ],
        }),
        "GET",
        "orders/{id}",
      );

      expect(valueOf(details, "upstream")).toBe("https://api.vendor.test/v1/v2/orders/{id}");
      expect(valueOf(details, "headers")).toEqual({ authorization: "Bearer other" });
      expect(valueOf(details, "responseSelect")).toBe(true);
      expect(entry(details, "responseInclude")?.field.type).toBe("path-list");
      expect(valueOf(details, "responseInclude")).toEqual(["data.id", "items[].name"]);
    });

    it("shows the caller access rules", () => {
      const details = buildProxyRouteDetails(
        proxy({
          access: {
            kind: "blocksToken",
            combine: "and",
            roles: { mode: "all", values: ["admin"] },
            permissions: { mode: "any", values: ["orders.read"] },
          },
        }),
        "GET",
        "orders/{id}",
      );

      expect(entry(details, "roles")?.field.label).toBe("Roles (caller needs all)");
      expect(valueOf(details, "roles")).toEqual(["admin"]);
      expect(valueOf(details, "permissions")).toEqual(["orders.read"]);
      expect(valueOf(details, "combine")).toBe("and");

      const open = buildProxyRouteDetails(
        proxy({
          access: {
            kind: "public",
            combine: "or",
            roles: { mode: "any", values: [] },
            permissions: { mode: "any", values: [] },
          },
        }),
        "GET",
        "orders/{id}",
      );
      expect(valueOf(open, "access")).toBe("public");
      expect(entry(open, "roles")).toBeUndefined();
    });

    it("treats an empty allowlist as the base path", () => {
      const details = buildProxyRouteDetails(proxy({ routes: [] }), "POST", "");

      expect(valueOf(details, "upstream")).toBe("https://api.vendor.test/v1");
    });

    it("says so when the saved endpoint was removed from the proxy", () => {
      const details = buildProxyRouteDetails(proxy(), "DELETE", "orders/{id}");

      expect(details.fields).toEqual([]);
      expect(details.message).toBe("This endpoint no longer exists on the proxy.");
      expect(details.link).toBeUndefined();
    });

    it("shares one proxy fetch between the Endpoint options and the panel", async () => {
      getProxy.mockResolvedValue(proxy());
      const data = { proxyId: "p1", routeMethod: "GET", routePath: "orders/{id}" };

      await field(NodeSchemaActionProxy, "route_composite").options(data, {});
      const details = await field(NodeSchemaActionProxy, "routeConfig").details(data, {});

      expect(getProxy).toHaveBeenCalledTimes(1);
      expect(valueOf(details, "upstream")).toBe("https://api.vendor.test/v1/orders/{id}");
    });
  });
});

describe("transform code v1", () => {
  it("transform is a passthrough", () => {
    const node = { id: "n", parameters: { mode: "all" } } as never;
    expect(NodeSchemaTransformCodeV1.transform?.(node)).toEqual(node);
  });

  it("exposes a mode select with both modes and defaults to all-items", () => {
    const mode = field(NodeSchemaTransformCodeV1, "mode");
    expect(mode.type).toBe("select");
    expect(mode.options).toEqual([
      { label: "Run Once for All Items", value: "all" },
      { label: "Run Once for Each Item", value: "each" },
    ]);
    expect(NodeSchemaTransformCodeV1.defaults.parameters.mode).toBe("all");
  });

  it("offers javascript and holds python back", () => {
    const language = field(NodeSchemaTransformCodeV1, "language");
    expect(language.type).toBe("select");
    expect(language.options).toEqual([
      { label: "JavaScript", value: "js" },
      { label: "Python", value: "py", disabled: true },
    ]);
    expect(NodeSchemaTransformCodeV1.defaults.parameters.language).toBe("js");
  });

  it("carries a single javascript code-editor field for the script", () => {
    const script = field(NodeSchemaTransformCodeV1, "script");
    expect(script.type).toBe("code-editor");
    expect(script.language).toBe("javascript");
    expect(script.dependsOn).toBeUndefined();
    expect(NodeSchemaTransformCodeV1.defaults.parameters.script).toBe("");
  });

  it("has no continue-on-error setting (the engine never reads it)", () => {
    expect(field(NodeSchemaTransformCodeV1, "settings.continueOnError")).toBeUndefined();
  });
});

describe("transform/splitOut v2 (SPEC2)", () => {
  const schema = NodeSchemasDefinition.transformsplitOutv2;

  it("has the documented defaults and fields", () => {
    expect(schema.defaults.parameters).toEqual({
      fields: [],
      include: "noOtherFields",
      fieldsToInclude: [],
      disableDotNotation: false,
    });
    expect(schema.schema.parameters.map((f) => [f.key, f.type])).toEqual([
      ["fields", "split-out-fields"],
      ["include", "select-with-description"],
      ["fieldsToInclude", "comma-list"],
      ["disableDotNotation", "switch"],
    ]);
  });

  it("Include offers the three values the server reads", () => {
    const include = schema.schema.parameters.find((f) => f.key === "include")!;
    expect((include.options as { value: string }[]).map((o) => o.value)).toEqual(["noOtherFields", "allOtherFields", "selectedOtherFields"]);
  });

  it("H11: Fields To Include shows only for Selected other fields and resets to an empty list", () => {
    const field = schema.schema.parameters.find((f) => f.key === "fieldsToInclude")!;
    expect(field.dependsOn).toEqual({ key: "include", value: "selectedOtherFields" });
    expect(field.defaultValue).toEqual([]);
    expect(field.placeholder).toBe("e.g. email, name");
  });
});

describe("transform/limit v2 (SPEC10)", () => {
  const schema = NodeSchemasDefinition.transformlimitv2;

  it("H3: defaults to Max Items 1 and Keep first, with no settings", () => {
    expect(schema.schema).toMatchObject({ type: "limit", category: "transform", version: "v2" });
    expect(schema.defaults).toEqual({ parameters: { maxItems: 1, keep: "first" }, settings: {} });
    expect(schema.schema.settings).toEqual([]);
    expect(schema.guide).toBeDefined();
  });

  it("H3/C8: Max Items is a required whole-number field from 1, with no info text", () => {
    const field = schema.schema.parameters.find((f) => f.key === "maxItems")!;
    expect(field).toMatchObject({ type: "number", label: "Max Items", required: true, min: 1, max: 2147483647, step: 1, wholeNumber: true, defaultValue: 1 });
    expect(field.info).toBeUndefined();
    // Saved on blur or Enter, so the field can be cleared and retyped without snapping back to the default 1.
    expect(field.commitOn).toBe("blur");
  });

  it("H4: Keep offers exactly First Items and Last Items, saved as first and last", () => {
    const field = schema.schema.parameters.find((f) => f.key === "keep")!;
    expect(field).toMatchObject({ type: "select", label: "Keep", defaultValue: "first" });
    expect(field.info).toBeUndefined();
    expect(field.options).toEqual([
      { value: "first", label: "First Items" },
      { value: "last", label: "Last Items" },
    ]);
    expect(schema.schema.parameters.map((f) => f.key)).toEqual(["maxItems", "keep"]);
  });
});

describe("transform/merge v2 (SPEC3)", () => {
  const schema = NodeSchemasDefinition.transformmergev2;

  it("H8: defaults, no settings and a fresh derived handle on creation", () => {
    expect(schema.defaults).toEqual({ parameters: { mode: "append", numberInputs: 2, runWhen: "all" }, settings: {} });
    expect(schema.schema.settings).toEqual([]);
    const a = schema.transform!({ id: "a", position: { x: 0, y: 0 }, data: {} } as never);
    const b = schema.transform!({ id: "b", position: { x: 0, y: 0 }, data: {} } as never);
    expect(a.parameters).not.toBe(b.parameters);
    expect(a.parameters).not.toBe(schema.defaults.parameters);
    expect(a.handle!.targets.map((t) => t.key)).toEqual(["merge-handle-target-1", "merge-handle-target-2"]);
  });

  it("C3: Number of Inputs is a number field from 2 to 10, applied on blur, kept within 2 to 10", () => {
    const field = schema.schema.parameters.find((f) => f.key === "numberInputs")!;
    expect(field).toMatchObject({ type: "number", min: 2, max: 10, step: 1, commitOn: "blur", defaultValue: 2 });
    const coerce = (value: unknown) => field.onChange!(value, {}, {} as never);
    expect(coerce(1)).toEqual({ numberInputs: 2 });
    expect(coerce(12)).toEqual({ numberInputs: 10 });
    expect(coerce(3.7)).toEqual({ numberInputs: 3 });
    expect(coerce(4)).toBeUndefined();
    expect(coerce(null)).toBeUndefined();
  });

  it("Run When is All or Any with a description, All by default", () => {
    const field = schema.schema.parameters.find((f) => f.key === "runWhen")!;
    expect(field).toMatchObject({ type: "select-with-description", label: "Run When", defaultValue: "all" });
    expect(field.options).toEqual([
      { value: "all", label: "All", description: "Output only when every connected input has data. Otherwise, output nothing." },
      { value: "any", label: "Any", description: "Output the data from every input that has some. Empty inputs are skipped." },
    ]);
  });

  const field = (key: string) => schema.schema.parameters.find((f) => f.key === key)!;
  const hidden = (key: string, data: AnyRec) => (field(key).hidden as (data: AnyRec) => boolean)(data);
  const combine = (options?: AnyRec, numberInputs = 2): AnyRec => ({ mode: "combineByPosition", numberInputs, runWhen: "all", ...(options ? { options } : {}) });
  const clash = (values: AnyRec) => ({ clashHandling: { values } });

  it("Mode is a dropdown with Append and Combine by Position", () => {
    expect(field("mode").options).toEqual([
      { value: "append", label: "Append" },
      { value: "combineByPosition", label: "Combine by Position" },
    ]);
  });

  it("the n8n options are saved in n8n's shape, in n8n's order, before Run When", () => {
    expect(schema.schema.parameters.map((f) => f.key)).toEqual([
      "mode",
      "numberInputs",
      "options.clashHandling",
      "options.clashHandling.values.resolveClash",
      "options.clashHandling.values.mergeMode",
      "options.clashHandling.values.overrideEmpty",
      "options.includeUnpaired",
      "runWhen",
    ]);
  });

  it("Append shows none of the Combine by Position options, and switching to Append drops them", () => {
    const append = { mode: "append", numberInputs: 2, runWhen: "all", options: clash({ resolveClash: "preferInput1" }) };
    for (const key of ["options.clashHandling", "options.clashHandling.values.resolveClash", "options.clashHandling.values.mergeMode",
      "options.clashHandling.values.overrideEmpty", "options.includeUnpaired"]) {
      expect(hidden(key, append)).toBe(true);
    }
    expect(field("mode").onChange!("append", append, {} as never)).toEqual({ options: undefined });
    expect(field("mode").onChange!("combineByPosition", append, {} as never)).toBeUndefined();
  });

  it("Clash Handling and Include Any Unpaired Items are always shown for Combine by Position, both off by default", () => {
    expect(hidden("options.clashHandling", combine())).toBe(false);
    expect(hidden("options.includeUnpaired", combine())).toBe(false);
    expect(field("options.clashHandling")).toMatchObject({ type: "switch", label: "Clash Handling", defaultValue: false });
    expect(field("options.includeUnpaired")).toMatchObject({ type: "switch", label: "Include Any Unpaired Items", defaultValue: false });
    // Editable: a displayValue would make it read-only.
    expect(field("options.clashHandling").displayValue).toBeUndefined();
  });

  it("turning Clash Handling on adds n8n's default (add input numbers); off removes it and keeps the other options", () => {
    const onChange = field("options.clashHandling").onChange!;
    expect(onChange(true, combine({ includeUnpaired: true, clashHandling: true }), {} as never)).toEqual({
      options: { includeUnpaired: true, clashHandling: { values: { resolveClash: "addSuffix" } } },
    });
    expect(onChange(false, combine({ includeUnpaired: true, clashHandling: false }), {} as never)).toEqual({ options: { includeUnpaired: true } });
  });

  it("When Field Values Clash shows only with Clash Handling on", () => {
    expect(hidden("options.clashHandling.values.resolveClash", combine())).toBe(true);
    expect(hidden("options.clashHandling.values.resolveClash", combine(clash({ resolveClash: "addSuffix" })))).toBe(false);
    expect(field("options.clashHandling.values.resolveClash")).toMatchObject({ type: "select", defaultValue: "addSuffix", optionsDependencies: ["numberInputs"] });
  });

  it("When Field Values Clash lists n8n's options for 2 inputs and for 3 or more", async () => {
    const options = field("options.clashHandling.values.resolveClash").options as (data: AnyRec) => Promise<unknown>;
    const two = [
      { value: "addSuffix", label: "Always Add Input Number to Field Names" },
      { value: "preferInput1", label: "Prefer Input 1 Version" },
      { value: "preferLast", label: "Prefer Input 2 Version" },
    ];
    expect(await options(combine(undefined, 2))).toEqual(two);
    expect(await options({ mode: "combineByPosition" })).toEqual(two);
    const many = [
      { value: "addSuffix", label: "Always Add Input Number to Field Names" },
      { value: "preferInput1", label: "Use Earliest Version" },
    ];
    expect(await options(combine(undefined, 3))).toEqual(many);
    expect(await options(combine(undefined, 10))).toEqual(many);
  });

  it("Merging Nested Fields and Minimize Empty Fields show only when the clash is not resolved by input numbers", () => {
    for (const key of ["options.clashHandling.values.mergeMode", "options.clashHandling.values.overrideEmpty"]) {
      expect(hidden(key, combine())).toBe(true);
      expect(hidden(key, combine(clash({ resolveClash: "addSuffix" })))).toBe(true);
      expect(hidden(key, combine(clash({})))).toBe(true);
      expect(hidden(key, combine(clash({ resolveClash: "preferInput1" })))).toBe(false);
      expect(hidden(key, combine(clash({ resolveClash: "preferLast" })))).toBe(false);
    }
    expect(field("options.clashHandling.values.mergeMode")).toMatchObject({ type: "select-with-description", label: "Merging Nested Fields", defaultValue: "deepMerge" });
    expect(field("options.clashHandling.values.mergeMode").options).toEqual([
      { value: "deepMerge", label: "Deep Merge", description: "Merge at every level of nesting" },
      { value: "shallowMerge", label: "Shallow Merge", description: "Merge at the top level only (all nested fields will come from the same input)" },
    ]);
    expect(field("options.clashHandling.values.overrideEmpty")).toMatchObject({ type: "switch", label: "Minimize Empty Fields", defaultValue: false });
  });

  it("choosing input numbers drops the hidden nested-field settings, as n8n does", () => {
    const onChange = field("options.clashHandling.values.resolveClash").onChange!;
    const data = combine({ includeUnpaired: true, ...clash({ resolveClash: "addSuffix", mergeMode: "shallowMerge", overrideEmpty: true }) });
    expect(onChange("addSuffix", data, {} as never)).toEqual({ options: { includeUnpaired: true, ...clash({ resolveClash: "addSuffix" }) } });
    expect(onChange("preferInput1", data, {} as never)).toBeUndefined();
  });
});

describe("logic/filter v2 (SPEC9)", () => {
  const schema = NodeSchemaLogicFilterV2;

  it("H3/H4: one unlabelled, transient filter-conditions field and the Filter guide (H12)", () => {
    expect(schema.schema).toMatchObject({ type: "filter", category: "logic", version: "v2", settings: [] });
    expect(schema.schema.parameters).toHaveLength(1);
    expect(schema.schema.parameters[0]).toMatchObject({ id: "filterConditions", type: "filter-conditions", key: "filterConditions", transient: true });
    expect(schema.schema.parameters[0].label).toBeUndefined();
    expect(schema.guide).toBe(NodeGuideLogicFilterV2);
  });

  it("H3/C11: each new node gets its own AND parameters with one blank string condition", () => {
    const a = schema.transform!({ id: "a", position: { x: 0, y: 0 }, data: {}, parameters: {} } as never);
    const b = schema.transform!({ id: "b", position: { x: 0, y: 0 }, data: {}, parameters: {} } as never);
    expect(a.parameters).toEqual({ conditionType: "and", conditions: [{ left: "", operator: "equals", right: "", type: "string" }] });
    expect(a.parameters).not.toBe(b.parameters);
    expect((a.parameters as AnyRec).conditions).not.toBe((b.parameters as AnyRec).conditions);
    expect(a.id).toBe("a");
  });

  it("H5: the field's onChange saves both real keys", () => {
    const conditions = [{ left: "{{ $json.status }}", operator: "equals", right: "paid", type: "string" }];
    expect(schema.schema.parameters[0].onChange!({ conditions, conditionType: "or" }, {}, {} as never)).toEqual({ conditions, conditionType: "or" });
  });
});

describe("action/iamUser v2 (logic#424)", () => {
  const schema = NodeSchemaActionIamUserV2;
  type Row = { key: string; label?: string; kind: string; required?: boolean; optional?: boolean; info?: string; defaultValue?: unknown };
  type Group = { group: string; rows: Row[] };
  const param = (key: string) => schema.schema.parameters.find((f) => f.key === key)!;
  const rowsOf = (operation: string, context: AnyRec = {}) => iamUserRows({ operation }, context) as Array<Row | Group>;
  const flat = (items: Array<Row | Group>): Row[] => items.flatMap((item) => ("group" in item ? item.rows : [item]));
  const rowKeys = (operation: string) => flat(rowsOf(operation)).map((row) => row.key);
  const row = (operation: string, key: string, context: AnyRec = {}) => flat(rowsOf(operation, context)).find((r) => r.key === key)!;

  it("H1/H2: a v2-only action schema whose defaults are Get Users' IAM request, with no base URL", () => {
    expect(schema.schema).toMatchObject({ type: "iamUser", category: "action", version: "v2", settings: [] });
    const defaults = schema.defaults.parameters;
    expect(Object.keys(defaults)).toEqual(["authenticationType", "clientId", "operation", "payload"]);
    expect(defaults).toMatchObject({ authenticationType: "clientCredential", clientId: "", operation: "getUsers" });
    expect(JSON.parse(defaults.payload as string)).toEqual({
      filter: { name: "", email: "", accountStates: [], roles: [], organizationIds: [] },
      page: 0,
      pageSize: 10,
      sort: { property: "CreatedDate", isDescending: true },
    });
    expect(schema.guide).toBe(NodeGuideActionIamUserV2);
    expect(schema.schema.parameters.map((f) => [f.key, f.type])).toEqual([
      ["authenticationType", "select"],
      ["clientId", "searchable-select"],
      ["operation", "select"],
      ["payload", "json-fields"],
    ]);
  });

  it("H1: the library card uses UserCog with the primary icon class only", () => {
    const card = NodeDefinitions.find((d) => d.type === "iamUser")!;
    expect(card).toMatchObject({ id: "action-iamUser-v2", category: "action", version: "v2", title: "Manage Users", defaultName: "Manage Users" });
    expect(card.handle).toEqual({ sources: [{ key: "source", label: "" }], targets: [{ key: "target", label: "" }] });
    expect(isValidElement(card.icon)).toBe(true);
    expect((card.icon as { props: { className: string } }).props.className).toBe("h-5 w-5 text-primary");
    expect(card.description).toBe(
      "Create, update, activate, deactivate and read your project's users, and manage their roles and access.",
    );
  });

  it("C1: authentication offers Client Credential and Blocks Authentication only, no None", () => {
    const field = param("authenticationType");
    expect(field.defaultValue).toBe("clientCredential");
    expect((field.options as { value: string; label: string }[]).map((o) => [o.value, o.label])).toEqual([
      ["clientCredential", "Client Credential"],
      ["blocksAuthentication", "Blocks Authentication"],
    ]);
  });

  it("H3/C17: the credential picker lists active credentials only, keeps an unmatched value and resets to ''", async () => {
    getClientCredentials.mockResolvedValue([
      { itemId: "c1", name: "Active one", isActive: true },
      { itemId: "c2", name: "Old one", isActive: false },
    ]);
    const field = param("clientId");
    expect(field.dependsOn).toEqual({ key: "authenticationType", value: "clientCredential", operator: "equals" });
    expect(field.defaultValue).toBe("");
    const options = await (field.options as (d: AnyRec, c: AnyRec) => Promise<unknown>)({}, {});
    expect(options).toEqual([{ value: "c1", label: "Active one" }]);
    expect(field.unmatchedLabel!("c9")).toBe("Not found or inactive (c9)");
  });

  it("C21: the operation select lists the 8 operations (Get Users first) and starts the new operation's payload", () => {
    const field = param("operation");
    expect(field.defaultValue).toBe("getUsers");
    expect((field.options as { value: string }[]).map((o) => o.value)).toEqual([
      "getUsers", "getUser", "createUser", "updateUser", "activateUser", "deactivateUser", "assignRoles", "revokeAccess",
    ]);
    const reset = field.onChange!("createUser", { operation: "createUser", payload: '{"userId":"u1"}' }, {} as never) as AnyRec;
    expect(reset).toEqual({ payload: iamUserPayload("createUser") });
    expect(JSON.parse(reset.payload as string)).toEqual({
      organizationId: "", email: "", firstName: "", lastName: "", userName: "", phoneNumber: "", language: "",
      roles: [], permissions: [], sendMail: true, notifyUser: true,
    });
  });

  it("H16: the Fields block is one saved json-fields field holding the payload", () => {
    expect(param("payload")).toMatchObject({ type: "json-fields", label: "Fields" });
    expect(param("payload").transient).toBeUndefined();
  });

  it("H16: each operation shows exactly IAM's request keys, optional rows and kinds", () => {
    expect(rowKeys("createUser")).toEqual([
      "organizationId", "email", "firstName", "lastName", "userName", "phoneNumber", "language", "roles", "permissions", "sendMail", "notifyUser",
    ]);
    expect(flat(rowsOf("createUser")).filter((r) => r.optional).map((r) => r.key)).toEqual(["userName", "phoneNumber", "language", "permissions"]);
    expect(rowKeys("updateUser")).toEqual(["itemId", "organizationId", "firstName", "lastName", "phoneNumber", "language"]);
    expect(flat(rowsOf("updateUser")).filter((r) => r.optional).map((r) => r.key)).toEqual(["lastName", "phoneNumber", "language"]);
    expect(row("updateUser", "itemId").required).toBe(true);
    expect(row("updateUser", "firstName").info).toBe("Blank keeps the current value. This node cannot clear a field.");
    expect(rowKeys("activateUser")).toEqual(["userId", "reason"]);
    expect(row("activateUser", "reason")).toMatchObject({ required: true, info: "At least 3 characters after trimming." });
    expect(rowKeys("deactivateUser")).toEqual(["userId"]);
    expect(rowKeys("getUser")).toEqual(["userId", "organizationId"]);
    expect(rowKeys("assignRoles")).toEqual(["userId", "organizationId", "roles", "permissions", "notifyUser"]);
    expect(rowKeys("revokeAccess")).toEqual(["userId", "organizationId", "notifyUser"]);
    expect(rowKeys("unknown")).toEqual([]);

    const getUsers = rowsOf("getUsers");
    expect(getUsers.map((item) => ("group" in item ? item.group : item.key))).toEqual(["filter", "page", "pageSize", "sort"]);
    expect((getUsers[3] as Group).rows.map((r) => [r.key, r.kind, r.defaultValue])).toEqual([
      ["property", "text", "CreatedDate"],
      ["isDescending", "bool", true],
    ]);
    const filter = getUsers[0] as Group;
    expect(filter.rows.map((r) => [r.key, r.kind])).toEqual([
      ["name", "text"],
      ["email", "text"],
      ["accountStates", "list"],
      ["roles", "list"],
      ["organizationIds", "list"],
    ]);
    expect(row("getUsers", "page")).toMatchObject({ kind: "int", defaultValue: 0, info: "0-based." });
    expect(row("getUsers", "pageSize")).toMatchObject({ kind: "int", defaultValue: 10, info: "1 to 100." });
    for (const operation of ["activateUser", "deactivateUser", "getUser", "assignRoles", "revokeAccess"]) {
      expect(row(operation, "userId").required).toBe(true);
    }
    expect(row("createUser", "sendMail")).toMatchObject({ kind: "bool", defaultValue: true });
    const notifyInfos = ["createUser", "assignRoles", "revokeAccess"].map((operation) => row(operation, "notifyUser").info);
    expect(new Set(notifyInfos).size).toBe(3);
    expect(row("assignRoles", "roles").required).toBe(true);
    expect(row("createUser", "roles").required).toBe(false);
  });

  it("H17: lists are free chips with no options or remote search", () => {
    for (const operation of ["createUser", "assignRoles", "getUsers"]) {
      for (const r of flat(rowsOf(operation)).filter((entry) => entry.kind === "list")) {
        expect(r).toMatchObject({ defaultValue: [] });
        expect("options" in r || "searchOptions" in r).toBe(false);
      }
    }
  });

  it("every operation's default payload is valid JSON with one key per row", () => {
    for (const operation of ["getUsers", "getUser", "createUser", "updateUser", "activateUser", "deactivateUser", "assignRoles", "revokeAccess"]) {
      const parsed = JSON.parse(iamUserPayload(operation)) as AnyRec;
      expect(Object.keys(parsed)).toEqual(rowsOf(operation).map((item) => ("group" in item ? item.group : item.key)));
    }
    expect(iamUserPayload("unknown")).toBe("{}");
  });

  it("H18: Create's organization is required unless the tenant is known to be single-org", () => {
    expect(row("createUser", "organizationId", { isMultiOrgEnabled: true }).required).toBe(true);
    expect(row("createUser", "organizationId", {}).required).toBe(true);
    expect(row("createUser", "organizationId", { isMultiOrgEnabled: false }).required).toBe(false);
    expect(row("createUser", "organizationId").kind).toBe("text");
  });

  it("H18: rowsContext reads the organization settings once", async () => {
    getOrganizationConfig.mockResolvedValue({ isMultiOrgEnabled: false, other: 1 });
    await expect(param("payload").rowsContext!({} as never)).resolves.toEqual({ isMultiOrgEnabled: false });
    expect(getOrganizationConfig).toHaveBeenCalledTimes(1);
  });

  it("guide: explains authentication, operations, errors and the action loop", () => {
    render(createElement(NodeGuideActionIamUserV2));
    expect(screen.getByRole("heading", { name: "Manage Users action" })).toBeTruthy();
    expect(screen.getByText(/manage your project's users from a workflow/)).toBeTruthy();
    expect(screen.getByText(/Blocks Authentication acts as the user or client/)).toBeTruthy();
    expect(screen.getByText(/uses the organization's default member roles/)).toBeTruthy();
    expect(screen.getByText(/Assign Roles sets the user's roles in the organization to exactly the roles you choose/)).toBeTruthy();
    expect(screen.queryByText(/Replace removes every role you did not select/)).toBeNull();
    expect(screen.queryByText(/A change someone else makes between the two can be lost/)).toBeNull();
    expect(screen.getByText(/can start itself in a loop/)).toBeTruthy();
  });
});

describe("Manual Trigger schema (#165)", () => {
  const NOTICE =
    "Starts a test run when you click Execute Workflow, or Execute step on a node after it. Publishing does nothing to this trigger: a published workflow never starts from it. Output: one empty item.";

  it("H3: triggermanualv2 is a v2 trigger with no settings and empty defaults", () => {
    const schema = NodeSchemasDefinition.triggermanualv2;
    expect(schema.schema).toMatchObject({ type: "manual", category: "trigger", version: "v2", settings: [] });
    expect(schema.defaults).toEqual({ parameters: {}, settings: {} });
    expect(schema.guide).toBeDefined();
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const node: any = { id: "m1", type: "manual" };
    expect(schema.transform?.(node)).toBe(node);
  });

  it("H3: the notice is a transient display field with the verbatim text and is never stored", () => {
    const fields = NodeSchemasDefinition.triggermanualv2.schema.parameters;
    expect(fields).toHaveLength(1);
    const notice = fields[0];
    expect(notice).toMatchObject({ id: "notice", key: "notice", type: "display", transient: true });
    expect(notice.label).toBe("How this trigger runs");
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    expect((notice.displayValue as any)?.({}, {})).toBe(NOTICE);
    expect(stripTransientKeys({ notice: "x" }, fields)).toEqual({});
  });

  it("H3: the guide is titled Manual Trigger with three steps and four notes", () => {
    const Guide = NodeSchemasDefinition.triggermanualv2.guide!;
    render(createElement(Guide));
    expect(screen.getByText("Manual Trigger")).toBeTruthy();
    expect(screen.getByText(/run the workflow from the editor with one click/)).toBeTruthy();
    expect(screen.getByText(/Click Execute Workflow. If the workflow has more than one trigger/)).toBeTruthy();
    expect(screen.getByText(/Set mock data on this trigger/)).toBeTruthy();
    expect(screen.getByText(/Each one is its own starting point/)).toBeTruthy();
  });
});
