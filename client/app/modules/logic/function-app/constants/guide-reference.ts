/**
 * The ctx reference: every member of the SDK (global types, no import) in plain words, with its real limits (from the
 * blocks-functions README), an example and the errors it can answer with. Names are the SDK's own. A test checks
 * that every member of the SDK declarations appears here, so a new SDK member cannot be forgotten.
 */

import { guideKeyPart, guideText, withText } from "@/modules/logic/function-app/utils/guide-text";

export type CtxGroupId = "request" | "caller" | "run" | "settings" | "data" | "messaging" | "platform" | "helpers" | "middleware";

export interface ICtxGroup {
  id: CtxGroupId;
  /** Heading in the guide (plain words), in the shown language. */
  title: string;
}

export interface ICtxItem {
  /** Unique, used as the editor tab target. */
  id: string;
  /** What the author types, e.g. `ctx.db`. */
  name: string;
  group: CtxGroupId;
  /** A short label next to the name (Data, Messaging, ...), in the shown language. */
  tag: string;
  /** What it is, in one or two plain sentences, in the shown language. */
  meaning: string;
  /** TypeScript signature lines, as in the SDK. */
  signature: string[];
  /** Methods or fields, when the item has several (shown as chips). */
  members?: string[];
  /** Real limits: label and value, in the shown language. */
  limits?: { label: string; value: string }[];
  example: string;
  /** Platform error codes it may answer with. */
  errors?: string[];
  /** SDK interfaces this item documents (a test checks each of their members is named here). */
  sdkTypes?: string[];
  /** Members of `FnContext` / `FnResources` this item documents. */
  covers?: string[];
  /** Text "Insert at cursor" puts in the file (defaults to the example). */
  insert?: string;
}

type ItemWords = Pick<ICtxItem, "tag" | "meaning" | "limits">;

/**
 * An item without its texts. `tag` is the tag id (`GUIDE_REF.TAG_<ID>`), `limitCount` says how many
 * `GUIDE_REF.<ITEM>_LIMIT_<n>_LABEL|VALUE` pairs it has; the meaning is `GUIDE_REF.<ITEM>_MEANING`.
 */
type CtxItemDef = Omit<ICtxItem, keyof ItemWords> & { tag: string; limitCount?: number };

const G = {
  request: "request",
  caller: "caller",
  run: "run",
  settings: "settings",
  data: "data",
  messaging: "messaging",
  platform: "platform",
  helpers: "helpers",
  middleware: "middleware",
} as const satisfies Record<string, CtxGroupId>;

/** The groups in the order of the guide; each title is `GUIDE_REF.GROUP_<ID>`. */
export const CTX_GROUPS: readonly ICtxGroup[] = (["request", "caller", "run", "settings", "data", "messaging", "platform", "helpers", "middleware"] as const).map((id) =>
  withText<{ id: CtxGroupId }, { title: string }>({ id }, { title: () => guideText(`GUIDE_REF.GROUP_${id.toUpperCase()}`) }),
);

const ITEM_DEFS: readonly CtxItemDef[] = [
  {
    id: "input",
    name: "input",
    group: G.request,
    tag: "REQUEST",
    signature: ["export default async (input, ctx) => { /* ... */ }", "type FnHandler<I = unknown, O = unknown> = (input: I, ctx: FnContext) => O | Promise<O>;"],
    example: `const hello: FnHandler<{ name?: string }> = async (input, ctx) => {
  return { hello: input.name ?? "world" };
};
export default hello;`,
  },
  {
    id: "ctx.request",
    covers: ["request"],
    sdkTypes: ["FnRequest"],
    name: "ctx.request",
    group: G.request,
    tag: "REQUEST",
    signature: [
      "ctx.request.method: string",
      "ctx.request.path: string",
      "ctx.request.params: Record<string, string>",
      "ctx.request.query: Record<string, string>",
      "ctx.request.headers: Record<string, string>",
      "ctx.request.headerLines: ReadonlyArray<readonly [string, string]>",
      "ctx.request.rawQuery: string",
      "ctx.request.idempotencyKey?: string",
      "ctx.request.ip: string",
      "ctx.request.json<T>(): Promise<T>",
      "ctx.request.text(): Promise<string>",
      "ctx.request.arrayBuffer(): Promise<ArrayBuffer>",
      "ctx.request.formData(): Promise<FormData>",
    ],
    members: ["method", "path", "params", "query", "headers", "headerLines", "rawQuery", "idempotencyKey", "ip", "json", "text", "arrayBuffer", "formData"],
    limitCount: 1,
    example: `const { orderId } = ctx.request.params; // route /orders/:orderId
const { id } = ctx.request.params; // route /start/:id? -- the key is missing when the caller left it out
const page = Number(ctx.request.query.page ?? "1");
const body = await ctx.request.json<{ qty: number }>();

// Called from a workflow step: do the work once, even when the step retries (same Idempotency-Key on every try).
const key = ctx.request.idempotencyKey;
if (key) {
  const keys = ctx.db.collection("step_keys");
  await keys.createIndex({ key: 1 }, { unique: true, expireAfterSeconds: 86400 }); // safe to repeat
  try {
    await keys.insertOne({ key, at: new Date() });
  } catch (error) {
    if ((error as { code?: string }).code === "FN_DB_DUPLICATE_KEY") return { repeated: true };
    throw error;
  }
}`,
    errors: ["FN_BODY_TOO_LARGE", "FN_ROUTE_NOT_FOUND"],
  },
  {
    id: "ctx.response",
    covers: ["response"],
    sdkTypes: ["FnResponse"],
    name: "ctx.response",
    group: G.request,
    tag: "ANSWER",
    signature: [
      "ctx.response.setStatus(code: number): FnResponse",
      "ctx.response.setHeader(name: string, value: string): FnResponse",
      "ctx.response.setCookie(name: string, value: string, options?: FnCookieOptions): FnResponse",
    ],
    members: ["setStatus", "setHeader", "setCookie"],
    example: `ctx.response.setStatus(201).setHeader("x-order-id", id);
ctx.response.setCookie("seen", "1", { maxAge: 3600, httpOnly: true, sameSite: "Lax" });
return { created: true };`,
  },
  {
    id: "return",
    name: "return value",
    group: G.request,
    tag: "ANSWER",
    signature: ["return <JSON value> | Response"],
    example: `return { ok: true, items: [] };
// or a stream:
return new Response("hello", { headers: { "content-type": "text/plain" } });`,
  },
  {
    id: "ctx.throwError",
    covers: ["throwError"],
    name: "ctx.throwError",
    group: G.request,
    tag: "ANSWER",
    signature: ["ctx.throwError(status: number, code: string, message: string, fix?: string): never"],
    example: `if (!input.sku) ctx.throwError(400, "ORDER_NO_SKU", "Say which product to order.", "Send a sku.");`,
    errors: ["FN_INVALID_INPUT", "FN_ERROR"],
  },
  {
    id: "ctx.user",
    covers: ["user"],
    sdkTypes: ["FnUser"],
    name: "ctx.user",
    group: G.caller,
    tag: "CALLER",
    signature: [
      "ctx.user: FnUser | null",
      "FnUser = { tenantId, userId, roles: string[], permissions: string[], organizationId, email, userName, displayName, phoneNumber, isAuthenticated, expireOn, requestUri, applicationDomain, impersonated, originalTenantId, impersonationSessionId, clientId, sessionId, sub?, claims }",
    ],
    members: ["tenantId", "userId", "roles", "permissions", "organizationId", "email", "userName", "displayName", "phoneNumber", "isAuthenticated", "expireOn", "requestUri", "applicationDomain", "impersonated", "originalTenantId", "impersonationSessionId", "clientId", "sessionId", "sub", "claims"],
    example: `const user = ctx.user;
if (user?.roles.includes("admin")) {
  ctx.log.info("admin call", { userId: user.userId, org: user.organizationId, email: user.email });
}
const rawClaim = user?.claims["custom_claim"];`,
    errors: ["FN_NO_TOKEN", "FN_BAD_TOKEN", "FN_WRONG_TENANT"],
  },
  {
    id: "ctx.token",
    covers: ["token"],
    name: "ctx.token",
    group: G.caller,
    tag: "CALLER",
    signature: ["ctx.token: string | undefined"],
    example: `if (ctx.token) {
  await fetch("https://api.example.com/me", { headers: { authorization: \`Bearer \${ctx.token}\` } });
}`,
    errors: ["FN_NO_TOKEN"],
  },
  {
    id: "ctx.auth.roles",
    covers: ["auth"],
    sdkTypes: ["FnAuth"],
    name: "ctx.auth.roles",
    group: G.caller,
    tag: "CALLER",
    signature: [
      "ctx.auth.roles: readonly string[]",
      "ctx.auth.permissions: readonly string[]",
      "ctx.auth.hasRole(role: string): boolean",
      "ctx.auth.hasPermission(permission: string): boolean",
    ],
    members: ["roles", "permissions", "hasRole", "hasPermission"],
    example: `if (!ctx.auth.roles.includes("admin")) ctx.throwError(403, "ORDER_FORBIDDEN", "Only admins can do this.", "Sign in as an admin.");
// code below runs only for admins`,
  },
  {
    id: "ctx.auth.permissions",
    name: "ctx.auth.permissions",
    group: G.caller,
    tag: "CALLER",
    signature: ["ctx.auth.permissions: readonly string[]"],
    members: ["permissions"],
    example: `if (!ctx.auth.permissions.includes("orders.write")) ctx.throwError(403, "ORDER_FORBIDDEN", "You may not change orders.", "Ask an admin for the orders.write permission.");
// code below runs only for callers who may write orders`,
  },
  {
    id: "ctx.auth.hasRole",
    name: "ctx.auth.hasRole",
    group: G.caller,
    tag: "CALLER",
    signature: ["ctx.auth.hasRole(role: string): boolean"],
    members: ["hasRole"],
    example: `const isAdmin = ctx.auth.hasRole("admin");
return { orders: isAdmin ? all : mine };`,
  },
  {
    id: "ctx.auth.hasPermission",
    name: "ctx.auth.hasPermission",
    group: G.caller,
    tag: "CALLER",
    signature: ["ctx.auth.hasPermission(permission: string): boolean"],
    members: ["hasPermission"],
    example: `if (ctx.auth.hasPermission("orders::write")) {
  // show the edit controls
}`,
  },
  {
    id: "ctx.requestId",
    covers: ["requestId"],
    name: "ctx.requestId",
    group: G.run,
    tag: "RUN",
    signature: ["ctx.requestId: string"],
    example: `ctx.log.info("started", { requestId: ctx.requestId });`,
  },
  {
    id: "ctx.functionId",
    covers: ["functionId"],
    name: "ctx.functionId",
    group: G.run,
    tag: "RUN",
    signature: ["ctx.functionId: string"],
    example: `ctx.log.info("running", { function: ctx.functionId });`,
  },
  {
    id: "ctx.tenantId",
    covers: ["tenantId"],
    name: "ctx.tenantId",
    group: G.run,
    tag: "RUN",
    signature: ["ctx.tenantId: string"],
    example: `const project = ctx.tenantId;`,
  },
  {
    id: "ctx.trigger",
    covers: ["trigger"],
    sdkTypes: ["FnTrigger", "FnActionSender"],
    name: "ctx.trigger",
    group: G.run,
    tag: "RUN",
    signature: ["ctx.trigger.type: 'http' | 'action' | 'queue' | 'schedule' | 'websocket'", "ctx.trigger.messageId?: string", "ctx.trigger.attempt?: number", "ctx.trigger.sender?: { tenantId, userId, organizationId, roles, permissions, email, isAuthenticated, impersonated, applicationDomain } (Blocks Actions only; no token; untrusted input)"],
    members: ["type", "messageId", "attempt", "sender"],
    example: `if (ctx.trigger.type === "queue" && (ctx.trigger.attempt ?? 0) > 2) {
  ctx.log.warn("third retry", { messageId: ctx.trigger.messageId });
}`,
  },
  {
    id: "ctx.config",
    covers: ["config"],
    name: "ctx.config",
    group: G.settings,
    tag: "SETTINGS",
    signature: ["ctx.config: Readonly<Record<string, string>>"],
    example: `const region = ctx.config.REGION ?? "eu";
const limit = Number(ctx.config.PAGE_SIZE ?? "20");`,
  },
  {
    id: "ctx.secrets",
    covers: ["secrets"],
    sdkTypes: ["FnSecrets"],
    name: "ctx.secrets.get",
    group: G.settings,
    tag: "SETTINGS",
    signature: ["ctx.secrets.get(name: string): Promise<string>"],
    members: ["get"],
    example: `const key = await ctx.secrets.get("STRIPE_KEY");
const response = await fetch("https://api.example.com", { headers: { authorization: \`Bearer \${key}\` } });`,
    errors: ["FN_SECRET_NOT_FOUND", "FN_SECRET_INVALID"],
  },
  {
    id: "ctx.db",
    covers: ["db"],
    sdkTypes: ["FnDb", "FnCollection"],
    name: "ctx.db",
    group: G.data,
    tag: "DATA",
    signature: [
      "ctx.db.collection<T>(name: string): FnCollection<T>",
      "ctx.db.transaction<R>(work: (tx) => Promise<R>): Promise<R>",
      "ctx.db.toObjectId(hex: string): FnObjectId",
      "ctx.db.newObjectId(): FnObjectId",
    ],
    members: ["find", "findOne", "insertOne", "insertMany", "updateOne", "updateMany", "deleteOne", "deleteMany", "countDocuments", "aggregate", "createIndex", "collection", "transaction", "toObjectId", "newObjectId"],
    limitCount: 9,
    example: `const orders = ctx.db.collection("orders");
const open = await orders.find({ status: "open" }, { limit: 20 });

const id = await ctx.db.transaction(async (tx) => {
  await tx.collection("stock").updateOne({ sku }, { $inc: { count: -1 } });
  const { insertedId } = await tx.collection("orders").insertOne({ sku, at: new Date() });
  return insertedId;
});`,
    errors: ["FN_DB_INVALID", "FN_DB_FORBIDDEN", "FN_DB_SYSTEM_COLLECTION", "FN_DB_UNAVAILABLE", "FN_DB_TOO_LARGE", "FN_DB_TX_EXPIRED", "FN_DB_DUPLICATE_KEY"],
  },
  {
    id: "ctx.cache",
    covers: ["cache"],
    sdkTypes: ["FnCache"],
    name: "ctx.cache",
    group: G.data,
    tag: "DATA",
    signature: [
      "ctx.cache.get<T>(key: string): Promise<T | null>",
      "ctx.cache.set(key: string, value: unknown, ttlSeconds: number): Promise<void>",
      "ctx.cache.delete(key: string): Promise<boolean>",
      "ctx.cache.increment(key: string, by: number, ttlSeconds: number): Promise<number>",
      "ctx.cache.setExpiry(key: string, ttlSeconds: number): Promise<boolean>",
      "ctx.cache.getMany<T>(keys: string[]): Promise<(T | null)[]>",
    ],
    members: ["get", "set", "delete", "increment", "setExpiry", "getMany"],
    limitCount: 4,
    example: `const hits = await ctx.cache.increment(\`rate:\${ctx.request.ip}\`, 1, 60);
if (hits > 30) ctx.throwError(429, "SLOW_DOWN", "Too many calls.", "Wait a minute.");`,
    errors: ["FN_CACHE_INVALID"],
  },
  {
    id: "ctx.queue.add",
    covers: ["queue"],
    sdkTypes: ["FnQueue", "FnQueueOptions"],
    name: "ctx.queue.add",
    group: G.messaging,
    tag: "MESSAGING",
    signature: [
      "ctx.queue.add(functionId: string, payload?: unknown, options?: FnQueueOptions): Promise<FnQueued>",
      "FnQueueOptions = { delaySeconds?: number; idempotencyKey?: string }",
    ],
    members: ["add", "delaySeconds", "idempotencyKey"],
    limitCount: 5,
    example: `await ctx.queue.add("send-mail", { orderId }, { idempotencyKey: \`mail-\${orderId}\` });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.schedule.runAt",
    covers: ["schedule"],
    sdkTypes: ["FnSchedule"],
    name: "ctx.schedule.runAt",
    group: G.messaging,
    tag: "MESSAGING",
    signature: ["ctx.schedule.runAt(time: Date | number | string, functionId: string, payload?: unknown, options?: { idempotencyKey?: string }): Promise<FnQueued>"],
    members: ["runAt"],
    limitCount: 2,
    example: `await ctx.schedule.runAt(Date.now() + 60 * 60_000, "reminder", { orderId });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.channels",
    covers: ["channels"],
    sdkTypes: ["FnChannels"],
    name: "ctx.channels",
    group: G.messaging,
    tag: "MESSAGING",
    signature: [
      "ctx.channels.publish(channel: string, message: unknown): Promise<void>",
      "ctx.channels.subscribe(channel: string, listener: (message: unknown) => void): Promise<() => Promise<void>>",
    ],
    members: ["publish", "subscribe"],
    limitCount: 3,
    example: `await ctx.channels.publish(\`room.\${room}\`, { text: "hi", from: ctx.user?.sub });`,
    errors: ["FN_CHANNELS_INVALID"],
  },
  {
    id: "ctx.send",
    covers: ["send"],
    sdkTypes: ["FnSend"],
    name: "ctx.send",
    group: G.messaging,
    tag: "MESSAGING",
    signature: [
      "ctx.send.workflow.<action>(data): Promise<FnSent>",
      "ctx.send.function.<functionId>(data): Promise<FnSent>",
      "FnSent = { eventId: string }",
    ],
    members: ["workflow", "function"],
    limitCount: 5,
    example: `// .blocks/actions.json: [{ "name": "order.created", "payload": { "orderId": "string", "total": "number" } }]
// 1. Start workflows that use the action fn.order.created
await ctx.send.workflow.order.created({ orderId, total });
// 2. Queue another function of this app (it needs the "action" trigger)
try {
  await ctx.send.function.notify({ userId });
} catch (error) {
  ctx.log.warn("send refused", { error: String(error) }); // FN_SEND_INVALID or FN_SEND_LIMIT
}`,
    errors: ["FN_SEND_INVALID", "FN_SEND_LIMIT"],
  },
  {
    id: "ctx.notify",
    covers: ["notify"],
    sdkTypes: ["FnNotifyRequest", "FnNotifyResult", "FnNotifySubscriptionFilter"],
    name: "ctx.notify",
    group: G.messaging,
    tag: "MESSAGING",
    signature: [
      "ctx.notify(request: FnNotifyRequest): Promise<FnNotifyResult>",
      "FnNotifyRequest = { name: string; namedUserIds?: string[]; organizationId?: string; payload?: unknown; subscriptionFilters?: FnNotifySubscriptionFilter[]; responseKey?: string; responseValue?: string }",
      "FnNotifySubscriptionFilter = { context?: string; actionName?: string; value?: string }",
      "FnNotifyResult = { accepted: boolean; reason?: 'disabled' }",
    ],
    members: ["name", "namedUserIds", "organizationId", "payload", "subscriptionFilters", "responseKey", "responseValue", "accepted", "reason", "context", "actionName", "value"],
    limitCount: 4,
    example: `// Secrets & Configs > Notification > Add notification: "order-shipped"
const result = await ctx.notify({
  name: "order-shipped",
  namedUserIds: [order.ownerId],
  organizationId: order.organizationId,
  payload: { orderId: order.id, title: "Your order is on its way" },
});
if (!result.accepted) ctx.log.info("order-shipped is turned off");`,
    errors: ["FN_NOTIFY_INVALID", "FN_NOTIFY_UNKNOWN", "FN_NOTIFY_BUILT_IN", "FN_NOTIFY_LIMIT", "FN_NOTIFY_UNAVAILABLE"],
  },
  {
    id: "ctx.websocket",
    covers: ["websocket"],
    sdkTypes: ["FnWebSocket"],
    name: "ctx.websocket",
    group: G.messaging,
    tag: "MESSAGING",
    signature: [
      "ctx.websocket.id: string",
      "ctx.websocket.send(data: string | object): void",
      "ctx.websocket.close(code?: number, reason?: string): void",
      "ctx.websocket.subscribe(channel: string): Promise<void>",
      "ctx.websocket.unsubscribe(channel: string): Promise<void>",
    ],
    members: ["id", "send", "close", "subscribe", "unsubscribe"],
    limitCount: 3,
    example: `if (event.type === "open") await ctx.websocket!.subscribe(\`room.\${ctx.request.params.room}\`);
if (event.type === "message") ctx.websocket!.send({ echo: event.data });`,
  },
  {
    id: "ctx.blocks",
    covers: ["blocks"],
    name: "ctx.blocks",
    group: G.platform,
    tag: "PLATFORM",
    signature: [
      "ctx.blocks: FnBlocks (BlocksClient & { readonly baseUrl: string | undefined })",
      "ctx.blocks.baseUrl: string | undefined",
      "ctx.blocks.iam.me(): Promise<BlocksQueryResponse<BlocksUser>>",
      "ctx.blocks.data.collection<T>(schemaName: string): BlocksDataCollection<T>",
      "ctx.blocks.mail.send(request): Promise<Record<string, unknown>>",
      "ctx.blocks.notifier.notify(request): Promise<Record<string, unknown>>",
      "ctx.blocks.logic.functions.call<T>(target: string, options?): Promise<T>",
    ],
    members: ["auth", "baseUrl", "config", "data", "http", "iam", "localization", "logic", "mail", "mfa", "notifier"],
    limitCount: 4,
    example: `const me = await ctx.blocks.iam.me();
const name = me.data?.firstName ?? "there";
const tasks = await ctx.blocks.data.collection("tasks").list();
// The API address for another Blocks client package (undefined when not set up):
const apiUrl = ctx.blocks.baseUrl;`,
    errors: ["FN_BLOCKS_UNAVAILABLE", "FN_BLOCKS_INVALID", "FN_NO_TOKEN"],
  },
  {
    id: "fetch",
    name: "fetch (outgoing calls)",
    group: G.platform,
    tag: "PLATFORM",
    signature: ["fetch(input: string | URL | Request, init?: RequestInit): Promise<Response>"],
    limitCount: 4,
    example: `const response = await fetch("https://api.example.com/items", { headers: { accept: "application/json" } });
const items = await response.json();`,
    errors: ["FN_FETCH_INVALID", "FN_FETCH_BLOCKED", "FN_FETCH_TOO_LARGE", "FN_FETCH_FAILED", "FN_FETCH_LOOP"],
  },
  {
    id: "ctx.log",
    covers: ["log"],
    sdkTypes: ["FnLog"],
    name: "ctx.log",
    group: G.helpers,
    tag: "HELPERS",
    signature: [
      "ctx.log.debug(message: string, data?: Record<string, unknown>): void",
      "ctx.log.info(message: string, data?: Record<string, unknown>): void",
      "ctx.log.warn(message: string, data?: Record<string, unknown>): void",
      "ctx.log.error(message: string, data?: Record<string, unknown>): void",
    ],
    members: ["debug", "info", "warn", "error"],
    limitCount: 3,
    example: `ctx.log.info("order created", { id, total });
ctx.log.error("payment failed", { reason: String(error) });`,
  },
  {
    id: "ctx.state",
    covers: ["state"],
    name: "ctx.state",
    group: G.helpers,
    tag: "HELPERS",
    signature: ["ctx.state: Record<string, unknown>"],
    example: `ctx.state.startedAt = Date.now();
// later, in an after hook:
const took = Date.now() - Number(ctx.state.startedAt);`,
  },
  {
    id: "before",
    name: "before",
    group: G.middleware,
    tag: "MIDDLEWARE",
    signature: ["before(input, ctx, next: FnNext): unknown", "type FnNext = (input?: unknown) => void"],
    members: ["before", "next"],
    limitCount: 1,
    example: `const gate: FnMiddleware = {
  before: (input, ctx, next) => {
    if (!ctx.user) return ctx.throwError(401, "SIGN_IN", "Sign in first.");
    next();
  },
};
export default gate;`,
    errors: ["FN_MIDDLEWARE_TIMEOUT"],
  },
  {
    id: "after",
    name: "after",
    group: G.middleware,
    tag: "MIDDLEWARE",
    signature: ["after(result: unknown, input, ctx): unknown"],
    members: ["after"],
    limitCount: 1,
    example: `after: (_result, _input, ctx) => {
  ctx.response.setHeader("x-ms", String(Date.now() - Number(ctx.state.startedAt)));
},`,
    errors: ["FN_MIDDLEWARE_TIMEOUT"],
  },
  {
    id: "error",
    name: "error",
    group: G.middleware,
    tag: "MIDDLEWARE",
    signature: ["error(error: unknown, input, ctx): unknown"],
    members: ["error"],
    example: `error: (error, _input, ctx) => {
  ctx.log.error("failed", { error: String(error) });
},`,
  },
  {
    id: "next",
    name: "next",
    group: G.middleware,
    tag: "MIDDLEWARE",
    signature: ["next(input?: unknown): void"],
    example: `before: (input, _ctx, next) => next({ ...(input as object), checkedAt: Date.now() }),`,
  },
];

/** The items; tag, meaning and limits follow the shown language (see `CtxItemDef`). */
export const CTX_ITEMS: readonly ICtxItem[] = ITEM_DEFS.map(({ tag, limitCount, ...def }) => {
  const key = guideKeyPart(def.id);
  const limits = limitCount
    ? () => Array.from({ length: limitCount }, (_, index) => ({ label: guideText(`GUIDE_REF.${key}_LIMIT_${index + 1}_LABEL`), value: guideText(`GUIDE_REF.${key}_LIMIT_${index + 1}_VALUE`) }))
    : () => undefined;
  return withText<Omit<ICtxItem, keyof ItemWords>, ItemWords>(def, {
    tag: () => guideText(`GUIDE_REF.TAG_${tag}`),
    meaning: () => guideText(`GUIDE_REF.${key}_MEANING`),
    limits,
  });
});

export const itemById = (id: string): ICtxItem | undefined => CTX_ITEMS.find((item) => item.id === id);

export const itemsOfGroup = (group: CtxGroupId): ICtxItem[] => CTX_ITEMS.filter((item) => item.group === group);

/** Items whose name, meaning or tag contain the text (case does not matter). */
export const searchItems = (text: string): ICtxItem[] => {
  const needle = text.trim().toLowerCase();
  if (!needle) return [...CTX_ITEMS];
  return CTX_ITEMS.filter((item) => `${item.name} ${item.tag} ${item.meaning}`.toLowerCase().includes(needle));
};

/** The item that documents each `ctx` member (`db`, `req`, ...). */
export const ITEM_OF_CONTEXT_MEMBER: Readonly<Record<string, string>> = Object.fromEntries(
  CTX_ITEMS.flatMap((item) => (item.covers ?? []).map((member) => [member, item.id])),
);

/** Each SDK interface and the item that documents it. */
export const ITEM_OF_INTERFACE: Readonly<Record<string, string>> = Object.fromEntries(
  CTX_ITEMS.flatMap((item) => (item.sdkTypes ?? []).map((name) => [name, item.id])),
);
