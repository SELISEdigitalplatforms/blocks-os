/**
 * The ctx reference: every member of the SDK (global types, no import) in plain words, with its real limits (from the
 * blocks-functions README), an example and the errors it can answer with. Names are the SDK's own. A test checks
 * that every member of the SDK declarations appears here, so a new SDK member cannot be forgotten.
 */

export type CtxGroupId = "request" | "caller" | "run" | "settings" | "data" | "messaging" | "platform" | "helpers" | "middleware";

export interface ICtxGroup {
  id: CtxGroupId;
  /** Heading in the guide (plain words). */
  title: string;
}

export interface ICtxItem {
  /** Unique, used as the editor tab target. */
  id: string;
  /** What the author types, e.g. `ctx.db`. */
  name: string;
  group: CtxGroupId;
  /** A short label next to the name (Data, Messaging, ...). */
  tag: string;
  /** What it is, in one or two plain sentences. */
  meaning: string;
  /** TypeScript signature lines, as in the SDK. */
  signature: string[];
  /** Methods or fields, when the item has several (shown as chips). */
  members?: string[];
  /** Real limits: label and value. */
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

const TAG = {
  ANSWER: "Answer",
  RUN: "Run",
  MESSAGING: "Messaging",
  MIDDLEWARE: "Middleware",
} as const;

export const CTX_GROUPS: readonly ICtxGroup[] = [
  { id: "request", title: "Request & answer" },
  { id: "caller", title: "Who is calling" },
  { id: "run", title: "Run info" },
  { id: "settings", title: "Settings" },
  { id: "data", title: "Data" },
  { id: "messaging", title: "Messaging" },
  { id: "platform", title: "Platform" },
  { id: "helpers", title: "Helpers" },
  { id: "middleware", title: "Middleware" },
];

export const CTX_ITEMS: readonly ICtxItem[] = [
  {
    id: "input",
    name: "input",
    group: G.request,
    tag: "Request",
    meaning: "The first argument of your function. For a web request it is the parsed body; for a background job or schedule it is the payload; for a live connection it is the event.",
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
    tag: "Request",
    meaning: "The web request that started the run: method, path, route params, query, headers and the caller's address. Platform headers (key, authorization, proxy and trace headers) are hidden. A workflow function step sends the header Idempotency-Key (executionId:nodeId:itemIndex), the same on every retry of that call: use ctx.request.headers[\"idempotency-key\"] with ctx.cache so the work is not done twice. The platform does not remove duplicates by it.",
    signature: [
      "ctx.request.method: string",
      "ctx.request.path: string",
      "ctx.request.params: Record<string, string>",
      "ctx.request.query: Record<string, string>",
      "ctx.request.headers: Record<string, string>",
      "ctx.request.headerLines: ReadonlyArray<readonly [string, string]>",
      "ctx.request.rawQuery: string",
      "ctx.request.ip: string",
      "ctx.request.json<T>(): Promise<T>",
      "ctx.request.text(): Promise<string>",
      "ctx.request.arrayBuffer(): Promise<ArrayBuffer>",
      "ctx.request.formData(): Promise<FormData>",
    ],
    members: ["method", "path", "params", "query", "headers", "headerLines", "rawQuery", "ip", "json", "text", "arrayBuffer", "formData"],
    limits: [{ label: "Request size", value: "set per function (body limit); bigger requests are refused with 413" }],
    example: `const { orderId } = ctx.request.params; // route /orders/:orderId
const { id } = ctx.request.params; // route /start/:id? -- the key is missing when the caller left it out
const page = Number(ctx.request.query.page ?? "1");
const body = await ctx.request.json<{ qty: number }>();

// Called from a workflow step: do the work once, even when the step retries.
const key = ctx.request.headers["idempotency-key"];
if (key && (await ctx.cache.increment(\`done:\${key}\`, 1, 3600)) > 1) return { repeated: true };`,
    errors: ["FN_BODY_TOO_LARGE", "FN_ROUTE_NOT_FOUND"],
  },
  {
    id: "ctx.response",
    covers: ["response"],
    sdkTypes: ["FnResponse"],
    name: "ctx.response",
    group: G.request,
    tag: TAG.ANSWER,
    meaning: "Sets the status, headers and cookies of the answer. CORS and security headers belong to the platform and cannot be changed.",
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
    tag: TAG.ANSWER,
    meaning: "What your function returns is the answer. Return data (it is sent as JSON) or a Response for streams and server-sent events.",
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
    tag: TAG.ANSWER,
    meaning: "Stops the run with an error answer. The caller gets { code, message, fix, requestId }. Use your own code names.",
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
    tag: "Caller",
    meaning: "The signed-in caller, shaped like the Blocks context (read-only), or null when the call came without a token. Public functions accept calls with no token, so always check for null. Text fields are an empty string and lists are empty when the token does not carry the value. The token itself is only in ctx.token. The raw token claims are in ctx.user.claims.",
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
    tag: "Caller",
    meaning: "The caller's raw sign-in token (already checked), for calling another API as the caller. It is undefined when there is no caller: actions, jobs, schedules and public calls without a token. A root admin who impersonates the project gets no token unless the function setting allowImpersonatedToken is on. Never log it, return it or store it.",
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
    tag: "Caller",
    meaning: "The roles in the caller's token, as a list. It is empty when there is no token. To stop a caller, check the list and call ctx.throwError. For one rule for the whole function, set roles and permissions in Settings → Trigger → Web address instead.",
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
    tag: "Caller",
    meaning: "The permissions in the caller's token, as a list. It is empty when there is no token. A role is not a permission: check each list on its own.",
    signature: ["ctx.auth.permissions: readonly string[]"],
    members: ["permissions"],
    example: `if (!ctx.auth.permissions.includes("orders.write")) ctx.throwError(403, "ORDER_FORBIDDEN", "You may not change orders.", "Ask an admin for the orders.write permission.");
// code below runs only for callers who may write orders`,
  },
  {
    id: "ctx.auth.hasRole",
    name: "ctx.auth.hasRole",
    group: G.caller,
    tag: "Caller",
    meaning: "True when the caller's token has the role (exact match). False when there is no token. It never stops the run, so use it to change what you return.",
    signature: ["ctx.auth.hasRole(role: string): boolean"],
    members: ["hasRole"],
    example: `const isAdmin = ctx.auth.hasRole("admin");
return { orders: isAdmin ? all : mine };`,
  },
  {
    id: "ctx.auth.hasPermission",
    name: "ctx.auth.hasPermission",
    group: G.caller,
    tag: "Caller",
    meaning: "True when the caller's token has the permission (exact match). False when there is no token. It never stops the run.",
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
    tag: TAG.RUN,
    meaning: "The id of this run. It is the same id you see in the Runs panel and in the answer's x-request-id header.",
    signature: ["ctx.requestId: string"],
    example: `ctx.log.info("started", { requestId: ctx.requestId });`,
  },
  {
    id: "ctx.functionId",
    covers: ["functionId"],
    name: "ctx.functionId",
    group: G.run,
    tag: TAG.RUN,
    meaning: "The id of the function that is running (the file name without .ts).",
    signature: ["ctx.functionId: string"],
    example: `ctx.log.info("running", { function: ctx.functionId });`,
  },
  {
    id: "ctx.tenantId",
    covers: ["tenantId"],
    name: "ctx.tenantId",
    group: G.run,
    tag: TAG.RUN,
    meaning: "The id of your project, as the platform knows it.",
    signature: ["ctx.tenantId: string"],
    example: `const project = ctx.tenantId;`,
  },
  {
    id: "ctx.trigger",
    covers: ["trigger"],
    sdkTypes: ["FnTrigger", "FnActionSender"],
    name: "ctx.trigger",
    group: G.run,
    tag: TAG.RUN,
    meaning: "What started the run: a web request, a Blocks action, a background job, a schedule or a live connection. For retries, attempt counts up from 0. For a Blocks action, the data and the sender are untrusted input: check them in your code. The function's access rules (Who can call) do not apply to action runs.",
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
    tag: "Settings",
    meaning: "Your project's non-secret settings, read-only. Values are text. Set them in Secrets & Configs.",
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
    tag: "Settings",
    meaning: "Reads one of your project's secrets. The secret must exist and be readable by functions. Never log or return it.",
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
    tag: "Data",
    meaning: "Your tenant's database (the one database of this project environment). Read and write documents in your own collections, and group changes in a transaction so they all happen or none do. Protected system collections (users, roles, permissions, secrets, data schemas and policies, Function* collections, system.*) are refused.",
    signature: [
      "ctx.db.collection<T>(name: string): FnCollection<T>",
      "ctx.db.transaction<R>(work: (tx) => Promise<R>): Promise<R>",
      "ctx.db.toObjectId(hex: string): FnObjectId",
      "ctx.db.newObjectId(): FnObjectId",
    ],
    members: ["find", "findOne", "insertOne", "insertMany", "updateOne", "updateMany", "deleteOne", "deleteMany", "countDocuments", "aggregate", "createIndex", "collection", "transaction", "toObjectId", "newObjectId"],
    limits: [
      { label: "Collection names", value: "letters, digits, _ . - and up to 120 characters; no $" },
      { label: "Protected collections", value: "IAM (Users, Roles, Permissions, Organizations, ...), Secrets, Data schemas/policies/validations, any Function* name and system.* are refused, in any case" },
      { label: "find", value: "100 documents by default, at most 1000; skip up to 100 000" },
      { label: "Answer size", value: "at most 900 KB or 1000 documents" },
      { label: "Query time", value: "5 seconds per query" },
      { label: "insertMany", value: "at most 1000 documents" },
      { label: "transaction", value: "10 seconds, then it is cancelled; use only tx inside" },
      { label: "Indexes", value: "20 per collection, 8 fields each" },
      { label: "aggregate", value: "only allowed stages; $out, $merge, $function, $accumulator and $where are refused" },
    ],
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
    tag: "Data",
    meaning: "A fast shared store for short-lived values: counters, tokens, results you do not want to compute again. Every value has a time to live.",
    signature: [
      "ctx.cache.get<T>(key: string): Promise<T | null>",
      "ctx.cache.set(key: string, value: unknown, ttlSeconds: number): Promise<void>",
      "ctx.cache.delete(key: string): Promise<boolean>",
      "ctx.cache.increment(key: string, by: number, ttlSeconds: number): Promise<number>",
      "ctx.cache.setExpiry(key: string, ttlSeconds: number): Promise<boolean>",
      "ctx.cache.getMany<T>(keys: string[]): Promise<(T | null)[]>",
    ],
    members: ["get", "set", "delete", "increment", "setExpiry", "getMany"],
    limits: [
      { label: "Key", value: "up to 256 characters" },
      { label: "Value", value: "JSON, up to 512 KB" },
      { label: "Time to live", value: "1 second to 7 days" },
      { label: "getMany", value: "up to 100 keys" },
    ],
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
    tag: TAG.MESSAGING,
    meaning: "Starts a function in the background, as a job. It runs at least once: a failed run is tried again with growing pauses (5 runs), then it shows as Failed in the Events tab (kept 7 days), where you can run it again. Make the job safe to run twice, or send an idempotency key.",
    signature: [
      "ctx.queue.add(functionId: string, payload?: unknown, options?: FnQueueOptions): Promise<FnQueued>",
      "FnQueueOptions = { delaySeconds?: number; idempotencyKey?: string }",
    ],
    members: ["add", "delaySeconds", "idempotencyKey"],
    limits: [
      { label: "Target", value: "any function of this app (no setting needed)" },
      { label: "Payload", value: "up to 256 KB" },
      { label: "Delay", value: "up to 30 days" },
      { label: "Idempotency key", value: "same key = added once within 24 hours" },
      { label: "Retries", value: "5 runs with backoff" },
    ],
    example: `await ctx.queue.add("send-mail", { orderId }, { idempotencyKey: \`mail-\${orderId}\` });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.schedule.runAt",
    covers: ["schedule"],
    sdkTypes: ["FnSchedule"],
    name: "ctx.schedule.runAt",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Runs a function once at a time you choose. Repeating schedules (every day, every hour) are planned and do not run yet; this one-time run does.",
    signature: ["ctx.schedule.runAt(time: Date | number | string, functionId: string, payload?: unknown, options?: { idempotencyKey?: string }): Promise<FnQueued>"],
    members: ["runAt"],
    limits: [
      { label: "Time", value: "up to 30 days ahead" },
      { label: "Payload", value: "up to 256 KB" },
    ],
    example: `await ctx.schedule.runAt(Date.now() + 60 * 60_000, "reminder", { orderId });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.channels",
    covers: ["channels"],
    sdkTypes: ["FnChannels"],
    name: "ctx.channels",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Send a message to everyone listening on a channel, for example live updates. It is fire and forget: a listener that is away misses the message.",
    signature: [
      "ctx.channels.publish(channel: string, message: unknown): Promise<void>",
      "ctx.channels.subscribe(channel: string, listener: (message: unknown) => void): Promise<() => Promise<void>>",
    ],
    members: ["publish", "subscribe"],
    limits: [
      { label: "Channel name", value: "letters, digits and _ . : - up to 128 characters" },
      { label: "Message", value: "JSON, up to 64 KB" },
      { label: "Channels", value: "up to 1000 per app instance" },
    ],
    example: `await ctx.channels.publish(\`room.\${room}\`, { text: "hi", from: ctx.user?.sub });`,
    errors: ["FN_CHANNELS_INVALID"],
  },
  {
    id: "ctx.send",
    covers: ["send"],
    sdkTypes: ["FnSend"],
    name: "ctx.send",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Starts workflows and other functions in the background. await waits until the send was accepted, not until the work finished. ctx.send.workflow.<name>(data): declare the action once in .blocks/actions.json (name and fields); a deploy registers the Blocks action fn.<name>, and a workflow uses it as its trigger. Flow: your function, the pod, Function BE checks, the Blocks bus, the workflow starts. await means the Function BE accepted it. ctx.send.function.<functionId>(data): any function of this app can be the target; it needs no setting. Flow: your function, the tenant Redis queue, the target runs in the background as a new run. await means it is queued. The platform checks the name (it must be declared in this deployed version; a wrong name or field is a type error and the deploy stops), the size, the rates and the depth. A deploy that removes an action a published workflow uses is stopped. A refused send throws, so you can catch it with try/catch; if you do not, the error is stored with the run. Use a workflow for a business process with steps, approvals or other services. Use ctx.send.function for code of this app that should run on its own. Use ctx.queue.add for a retried job of this same function, with a delay or an idempotency key.",
    signature: [
      "ctx.send.workflow.<action>(data): Promise<FnSent>",
      "ctx.send.function.<functionId>(data): Promise<FnSent>",
      "FnSent = { eventId: string }",
    ],
    members: ["workflow", "function"],
    limits: [
      { label: "Data", value: "a JSON object, up to 64 KB" },
      { label: "Per run", value: "up to 100 sends" },
      { label: "Per second", value: "20 sends per second for the whole project" },
      { label: "Depth", value: "5 deep: a send from a run that a send started counts one more; deeper sends are refused" },
      { label: "Actions file", value: ".blocks/actions.json: [{ name, label?, payload }]; payload field types: string, number, boolean, string[], number[], object, object[]" },
    ],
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
    tag: TAG.MESSAGING,
    meaning:
      "Sends one Blocks notification. Step 1: create the notification in Secrets & Configs, Notification, Add notification. Its settings decide who receives it and on which channels (in-app, push, offline). Step 2: call ctx.notify with its name. The fields are the Blocks (Genesis) notification fields, nothing else. name: the notification configuration of this project. namedUserIds: the users the event is about (the record owner, the affected user); \"Affected users only\" and \"Also notify the users named by the sending service\" use them; at most 500. organizationId: the organization of the send (a function sends without a user token, so this one is used). payload: the event data, any object (sent as JSON) or a JSON string, at most 256 KB as JSON text. subscriptionFilters: { context, actionName, value }, carried with the notification so a client page can match it; they do not choose who receives it. responseKey, responseValue: carried with the notification so a page can match job results and progress. await means Blocks accepted it, not that it was delivered. Built-in notifications cannot be sent from functions. A notification the project turned off sends nothing and answers { accepted: false, reason: \"disabled\" }. The run log gets one line: notify <name> → accepted, disabled or error.",
    signature: [
      "ctx.notify(request: FnNotifyRequest): Promise<FnNotifyResult>",
      "FnNotifyRequest = { name: string; namedUserIds?: string[]; organizationId?: string; payload?: unknown; subscriptionFilters?: FnNotifySubscriptionFilter[]; responseKey?: string; responseValue?: string }",
      "FnNotifySubscriptionFilter = { context?: string; actionName?: string; value?: string }",
      "FnNotifyResult = { accepted: boolean; reason?: 'disabled' }",
    ],
    members: ["name", "namedUserIds", "organizationId", "payload", "subscriptionFilters", "responseKey", "responseValue", "accepted", "reason", "context", "actionName", "value"],
    limits: [
      { label: "Payload", value: "an object or a JSON string, up to 256 KB as JSON text" },
      { label: "Named users", value: "up to 500 user ids" },
      { label: "Per second", value: "50 notifications per second per instance (burst 100)" },
      { label: "Configurations", value: "your own only; built-in configurations are refused" },
    ],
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
    tag: TAG.MESSAGING,
    meaning: "The live connection of a function with the websocket trigger. It is null in every other run. Subscribe it to channels to push messages to the browser.",
    signature: [
      "ctx.websocket.id: string",
      "ctx.websocket.send(data: string | object): void",
      "ctx.websocket.close(code?: number, reason?: string): void",
      "ctx.websocket.subscribe(channel: string): Promise<void>",
      "ctx.websocket.unsubscribe(channel: string): Promise<void>",
    ],
    members: ["id", "send", "close", "subscribe", "unsubscribe"],
    limits: [
      { label: "Message", value: "text only, up to 64 KB" },
      { label: "Rate", value: "20 messages per second" },
      { label: "Channels", value: "up to 20 per socket" },
    ],
    example: `if (event.type === "open") await ctx.websocket!.subscribe(\`room.\${ctx.request.params.room}\`);
if (event.type === "message") ctx.websocket!.send({ echo: event.data });`,
  },
  {
    id: "ctx.blocks",
    covers: ["blocks"],
    name: "ctx.blocks",
    group: G.platform,
    tag: "Platform",
    meaning: "A ready Blocks client (@seliseblocks/client) for your project's Blocks APIs: users and roles, data, mail, notifications and more. It calls as the person who called your function, with their token. Runs without a caller (actions, jobs, schedules) call without a token.",
    signature: [
      "ctx.blocks: BlocksClient",
      "ctx.blocks.iam.me(): Promise<BlocksQueryResponse<BlocksUser>>",
      "ctx.blocks.data.collection<T>(schemaName: string): BlocksDataCollection<T>",
      "ctx.blocks.mail.send(request): Promise<Record<string, unknown>>",
      "ctx.blocks.notifier.notify(request): Promise<Record<string, unknown>>",
      "ctx.blocks.logic.functions.call<T>(target: string, options?): Promise<T>",
    ],
    members: ["auth", "config", "data", "http", "iam", "localization", "logic", "mail", "mfa", "notifier"],
    limits: [
      { label: "Address", value: "your project's Blocks API only; the sign-in token is never sent anywhere else" },
      { label: "Caller", value: "the caller's token, fetched only when a call needs it" },
      { label: "Errors", value: "a failed call throws; catch it to answer your own way" },
    ],
    example: `const me = await ctx.blocks.iam.me();
const name = me.data?.firstName ?? "there";
const tasks = await ctx.blocks.data.collection("tasks").list();`,
    errors: ["FN_BLOCKS_UNAVAILABLE", "FN_BLOCKS_INVALID", "FN_NO_TOKEN"],
  },
  {
    id: "fetch",
    name: "fetch (outgoing calls)",
    group: G.platform,
    tag: "Platform",
    meaning: "Use only the global fetch for every outgoing HTTP call. The modules http, https, http2, net, tls, dgram and dns (also as node:http and so on) are refused: the lint step stops the deploy. Libraries that use them need their fetch mode (axios: adapter: \"fetch\"). Call public addresses only; call Blocks APIs through ctx.blocks.",
    signature: ["fetch(input: string | URL | Request, init?: RequestInit): Promise<Response>"],
    limits: [
      { label: "Address", value: "http or https, no user name or password, public addresses only" },
      { label: "Body", value: "request and answer up to 100 MB each" },
      { label: "Time", value: "the whole call, body included, must end within 5 minutes" },
      { label: "Refused modules", value: "http, https, http2, net, tls, dgram, dns, child_process, worker_threads, cluster, vm, inspector" },
    ],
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
    tag: "Helpers",
    meaning: "Writes a log line you can read in the Logs panel and under Details of a run. Secret-looking values are hidden for you. debug lines go to the app instance log only, not to the Logs panel.",
    signature: [
      "ctx.log.debug(message: string, data?: Record<string, unknown>): void",
      "ctx.log.info(message: string, data?: Record<string, unknown>): void",
      "ctx.log.warn(message: string, data?: Record<string, unknown>): void",
      "ctx.log.error(message: string, data?: Record<string, unknown>): void",
    ],
    members: ["debug", "info", "warn", "error"],
    limits: [
      { label: "Message", value: "up to 2048 characters" },
      { label: "Data", value: "up to 4 KB of JSON (a preview is kept beyond that)" },
      { label: "Rate", value: "20 lines per second per function and app instance" },
    ],
    example: `ctx.log.info("order created", { id, total });
ctx.log.error("payment failed", { reason: String(error) });`,
  },
  {
    id: "ctx.state",
    covers: ["state"],
    name: "ctx.state",
    group: G.helpers,
    tag: "Helpers",
    meaning: "A scratch object for this run, shared by middleware and your function. Set a value in a before hook and read it later, for example a start time.",
    signature: ["ctx.state: Record<string, unknown>"],
    example: `ctx.state.startedAt = Date.now();
// later, in an after hook:
const took = Date.now() - Number(ctx.state.startedAt);`,
  },
  {
    id: "before",
    name: "before",
    group: G.middleware,
    tag: TAG.MIDDLEWARE,
    meaning: "Runs before your function, in order. Call next() to go on. Return without calling next() to answer right away: the function does not run.",
    signature: ["before(input, ctx, next: FnNext): unknown", "type FnNext = (input?: unknown) => void"],
    members: ["before", "next"],
    limits: [{ label: "Time", value: "5 seconds per hook, then FN_MIDDLEWARE_TIMEOUT (504)" }],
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
    tag: TAG.MIDDLEWARE,
    meaning: "Runs after your function (web requests only), in reverse order, with the result. Return a new result to replace it, or nothing to keep it.",
    signature: ["after(result: unknown, input, ctx): unknown"],
    members: ["after"],
    limits: [{ label: "Time", value: "5 seconds per hook" }],
    example: `after: (_result, _input, ctx) => {
  ctx.response.setHeader("x-ms", String(Date.now() - Number(ctx.state.startedAt)));
},`,
    errors: ["FN_MIDDLEWARE_TIMEOUT"],
  },
  {
    id: "error",
    name: "error",
    group: G.middleware,
    tag: TAG.MIDDLEWARE,
    meaning: "Runs when the function or a later middleware throws. Return an answer to recover, or nothing to pass the error on. The caller then gets the standard error answer.",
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
    tag: TAG.MIDDLEWARE,
    meaning: "The function a before hook calls to go on. next(newInput) gives the next step a changed input. Call it at most once.",
    signature: ["next(input?: unknown): void"],
    example: `before: (input, _ctx, next) => next({ ...(input as object), checkedAt: Date.now() }),`,
  },
];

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
