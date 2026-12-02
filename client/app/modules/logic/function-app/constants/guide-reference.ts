/**
 * The ctx reference: every member of the SDK (`@blocks/functions`) in plain words, with its real limits (from the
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
    example: `import type { FnHandler } from "@blocks/functions";

const hello: FnHandler<{ name?: string }> = async (input, ctx) => {
  return { hello: input.name ?? "world" };
};
export default hello;`,
  },
  {
    id: "ctx.req",
    covers: ["req"],
    sdkTypes: ["FnRequest"],
    name: "ctx.req",
    group: G.request,
    tag: "Request",
    meaning: "The web request that started the run: method, path, route params, query, headers and the caller's address. Platform headers (key, authorization, proxy and trace headers) are hidden.",
    signature: [
      "ctx.req.method: string",
      "ctx.req.path: string",
      "ctx.req.params: Record<string, string>",
      "ctx.req.query: Record<string, string>",
      "ctx.req.headers: Record<string, string>",
      "ctx.req.ip: string",
      "ctx.req.json<T>(): Promise<T>",
      "ctx.req.text(): Promise<string>",
      "ctx.req.formData(): Promise<FormData>",
    ],
    members: ["method", "path", "params", "query", "headers", "ip", "json", "text", "formData"],
    limits: [{ label: "Request size", value: "set per function (body limit); bigger requests are refused with 413" }],
    example: `const { orderId } = ctx.req.params;
const page = Number(ctx.req.query.page ?? "1");
const body = await ctx.req.json<{ qty: number }>();`,
    errors: ["FN_BODY_TOO_LARGE", "FN_ROUTE_NOT_FOUND"],
  },
  {
    id: "ctx.res",
    covers: ["res"],
    sdkTypes: ["FnResponse"],
    name: "ctx.res",
    group: G.request,
    tag: TAG.ANSWER,
    meaning: "Sets the status, headers and cookies of the answer. CORS and security headers belong to the platform and cannot be changed.",
    signature: [
      "ctx.res.status(code: number): FnResponse",
      "ctx.res.header(name: string, value: string): FnResponse",
      "ctx.res.cookie(name: string, value: string, options?: FnCookieOptions): FnResponse",
    ],
    members: ["status", "header", "cookie"],
    example: `ctx.res.status(201).header("x-order-id", id);
ctx.res.cookie("seen", "1", { maxAge: 3600, httpOnly: true, sameSite: "Lax" });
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
    id: "ctx.fail",
    covers: ["fail"],
    name: "ctx.fail",
    group: G.request,
    tag: TAG.ANSWER,
    meaning: "Stops the run with an error answer. The caller gets { code, message, fix, requestId }. Use your own code names.",
    signature: ["ctx.fail(status: number, code: string, message: string, fix?: string): never"],
    example: `if (!input.sku) ctx.fail(400, "ORDER_NO_SKU", "Say which product to order.", "Send a sku.");`,
    errors: ["FN_INVALID_INPUT", "FN_ERROR"],
  },
  {
    id: "ctx.user",
    covers: ["user"],
    name: "ctx.user",
    group: G.caller,
    tag: "Caller",
    meaning: "The verified sign-in claims of the caller, or null when the call came without a token. Public functions accept calls with no token, so always check for null.",
    signature: ["ctx.user: FnUser | null", "type FnUser = Readonly<Record<string, unknown>> & { readonly sub?: string }"],
    members: ["sub"],
    example: `const who = ctx.user?.sub ?? "guest";
ctx.log.info("called", { who });`,
    errors: ["FN_NO_TOKEN", "FN_BAD_TOKEN", "FN_WRONG_TENANT"],
  },
  {
    id: "ctx.auth.require",
    covers: ["auth"],
    sdkTypes: ["FnAuth"],
    name: "ctx.auth.require",
    group: G.caller,
    tag: "Caller",
    meaning: "Stops the run unless the caller's token has the permission or role. Answers 403 when it lacks it, and 401 when there is no token. For one rule for the whole function, set roles and permissions in Settings → Trigger → Web address instead.",
    signature: ["ctx.auth.require(permission: string): void"],
    members: ["require"],
    example: `ctx.auth.require("orders::write");
// code below runs only for callers who may write orders`,
    errors: ["FN_FORBIDDEN", "FN_NO_TOKEN"],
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
    sdkTypes: ["FnTrigger"],
    name: "ctx.trigger",
    group: G.run,
    tag: TAG.RUN,
    meaning: "What started the run: a web request, a Blocks action, a background job, a schedule or a live connection. For retries, attempt counts up from 0.",
    signature: ["ctx.trigger.type: 'http' | 'action' | 'queue' | 'schedule' | 'websocket'", "ctx.trigger.messageId?: string", "ctx.trigger.attempt?: number"],
    members: ["type", "messageId", "attempt"],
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
    id: "ctx.secret",
    covers: ["secret"],
    name: "ctx.secret",
    group: G.settings,
    tag: "Settings",
    meaning: "Reads one of your project's secrets. The secret must exist and be readable by functions. Never log or return it.",
    signature: ["ctx.secret(name: string): Promise<string>"],
    example: `const key = await ctx.secret("STRIPE_KEY");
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
    meaning: "Your project database. Read and write documents in collections, and group changes in a transaction so they all happen or none do.",
    signature: [
      "ctx.db.collection<T>(name: string): FnCollection<T>",
      "ctx.db.transaction<R>(work: (tx) => Promise<R>): Promise<R>",
      "ctx.db.objectId(hex?: string): FnObjectId",
    ],
    members: ["find", "findOne", "insertOne", "insertMany", "updateOne", "updateMany", "deleteOne", "deleteMany", "countDocuments", "aggregate", "createIndex", "collection", "transaction", "objectId"],
    limits: [
      { label: "Collection names", value: "letters, digits, _ . - and up to 120 characters; not system.*, no $" },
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
    errors: ["FN_DB_INVALID", "FN_DB_FORBIDDEN", "FN_DB_UNAVAILABLE", "FN_DB_TOO_LARGE", "FN_DB_TX_EXPIRED", "FN_DB_DUPLICATE_KEY"],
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
      "ctx.cache.del(key: string): Promise<boolean>",
      "ctx.cache.incr(key: string, by: number, ttlSeconds: number): Promise<number>",
      "ctx.cache.expire(key: string, ttlSeconds: number): Promise<boolean>",
      "ctx.cache.mget<T>(keys: string[]): Promise<(T | null)[]>",
    ],
    members: ["get", "set", "del", "incr", "expire", "mget"],
    limits: [
      { label: "Key", value: "up to 256 characters" },
      { label: "Value", value: "JSON, up to 512 KB" },
      { label: "Time to live", value: "1 second to 7 days" },
      { label: "mget", value: "up to 100 keys" },
    ],
    example: `const hits = await ctx.cache.incr(\`rate:\${ctx.req.ip}\`, 1, 60);
if (hits > 30) ctx.fail(429, "SLOW_DOWN", "Too many calls.", "Wait a minute.");`,
    errors: ["FN_CACHE_INVALID"],
  },
  {
    id: "ctx.queue.send",
    covers: ["queue"],
    sdkTypes: ["FnQueue", "FnQueueOptions"],
    name: "ctx.queue.send",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Starts a function in the background, as a job. It runs at least once: a failed run is tried again with growing pauses (5 runs), then goes to the dead-letter stream. Make the job safe to run twice, or send an idempotency key.",
    signature: [
      "ctx.queue.send(functionId: string, payload?: unknown, options?: FnQueueOptions): Promise<FnQueued>",
      "FnQueueOptions = { delaySeconds?: number; idempotencyKey?: string }",
    ],
    members: ["send", "delaySeconds", "idempotencyKey"],
    limits: [
      { label: "Target", value: "a function with the action trigger" },
      { label: "Payload", value: "up to 256 KB" },
      { label: "Delay", value: "up to 30 days" },
      { label: "Idempotency key", value: "same key = sent once within 24 hours" },
      { label: "Retries", value: "5 runs with backoff" },
    ],
    example: `await ctx.queue.send("send-mail", { orderId }, { idempotencyKey: \`mail-\${orderId}\` });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.schedule.at",
    covers: ["schedule"],
    sdkTypes: ["FnSchedule"],
    name: "ctx.schedule.at",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Runs a function once at a time you choose. Repeating schedules (every day, every hour) are set in the function's settings, not here. On the free plan, schedules run when the app is awake.",
    signature: ["ctx.schedule.at(time: Date | number | string, functionId: string, payload?: unknown, options?: { idempotencyKey?: string }): Promise<FnQueued>"],
    members: ["at"],
    limits: [
      { label: "Time", value: "up to 30 days ahead" },
      { label: "Payload", value: "up to 256 KB" },
    ],
    example: `await ctx.schedule.at(Date.now() + 60 * 60_000, "reminder", { orderId });`,
    errors: ["FN_QUEUE_INVALID"],
  },
  {
    id: "ctx.pubsub",
    covers: ["pubsub"],
    sdkTypes: ["FnPubSub"],
    name: "ctx.pubsub",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "Send a message to everyone listening on a channel, for example live updates. It is fire and forget: a listener that is away misses the message.",
    signature: [
      "ctx.pubsub.publish(channel: string, message: unknown): Promise<void>",
      "ctx.pubsub.subscribe(channel: string, listener: (message: unknown) => void): Promise<() => Promise<void>>",
    ],
    members: ["publish", "subscribe"],
    limits: [
      { label: "Channel name", value: "letters, digits and _ . : - up to 128 characters" },
      { label: "Message", value: "JSON, up to 64 KB" },
      { label: "Channels", value: "up to 1000 per app instance" },
    ],
    example: `await ctx.pubsub.publish(\`room.\${room}\`, { text: "hi", from: ctx.user?.sub });`,
    errors: ["FN_PUBSUB_INVALID"],
  },
  {
    id: "ctx.socket",
    covers: ["socket"],
    sdkTypes: ["FnSocket"],
    name: "ctx.socket",
    group: G.messaging,
    tag: TAG.MESSAGING,
    meaning: "The live connection of a function with the websocket trigger. It is null in every other run. Subscribe it to channels to push messages to the browser.",
    signature: [
      "ctx.socket.id: string",
      "ctx.socket.send(data: string | object): void",
      "ctx.socket.close(code?: number, reason?: string): void",
      "ctx.socket.subscribe(channel: string): Promise<void>",
      "ctx.socket.unsubscribe(channel: string): Promise<void>",
    ],
    members: ["id", "send", "close", "subscribe", "unsubscribe"],
    limits: [
      { label: "Message", value: "text only, up to 64 KB" },
      { label: "Rate", value: "20 messages per second" },
      { label: "Channels", value: "up to 20 per socket" },
    ],
    example: `if (event.type === "open") await ctx.socket!.subscribe(\`room.\${ctx.req.params.room}\`);
if (event.type === "message") ctx.socket!.send({ echo: event.data });`,
  },
  {
    id: "ctx.blocks.call",
    covers: ["blocks"],
    sdkTypes: ["FnBlocks"],
    name: "ctx.blocks.call",
    group: G.platform,
    tag: "Platform",
    meaning: "Calls a Blocks API for the person who called your function, with their token. Only endpoints on your project's Blocks API list can be called.",
    signature: ["ctx.blocks.call<T>(endpoint: string, options?: { params?: Record<string, string>; query?: Record<string, string>; body?: unknown }): Promise<{ status: number; body: T }>"],
    members: ["call"],
    limits: [
      { label: "Answer", value: "up to 512 KB" },
      { label: "Time", value: "8 seconds" },
      { label: "Query", value: "up to 50 parameters" },
      { label: "Redirects", value: "not followed" },
    ],
    example: `const { status, body } = await ctx.blocks.call<{ name: string }>("identity.me");
if (status !== 200) ctx.fail(502, "ME_FAILED", "Could not read your profile.");`,
    errors: ["FN_BLOCKS_NOT_ALLOWED", "FN_BLOCKS_INVALID", "FN_NO_TOKEN"],
  },
  {
    id: "ctx.call",
    covers: ["call"],
    name: "ctx.call",
    group: G.platform,
    tag: "Platform",
    meaning: "Calls another function of your project right away, in the same process. It can also start a workflow with wf:<workflowId>.",
    signature: ["ctx.call<T>(target: string, payload?: unknown): Promise<T>"],
    limits: [{ label: "Depth", value: "functions may call each other up to 5 levels deep" }],
    example: `const price = await ctx.call<{ total: number }>("price-order", { items });
const run = await ctx.call<{ executionId: string }>("wf:onboarding", { userId });`,
    errors: ["FN_CALL_DEPTH", "FN_NOT_FOUND", "FN_WORKFLOW_INVALID"],
  },
  {
    id: "ctx.log",
    covers: ["log"],
    sdkTypes: ["FnLog"],
    name: "ctx.log",
    group: G.helpers,
    tag: "Helpers",
    meaning: "Writes a log line you can read in the Logs panel and under Details of a run. Secret-looking values are hidden for you.",
    signature: [
      "ctx.log.info(message: string, data?: Record<string, unknown>): void",
      "ctx.log.warn(message: string, data?: Record<string, unknown>): void",
      "ctx.log.error(message: string, data?: Record<string, unknown>): void",
    ],
    members: ["info", "warn", "error"],
    limits: [
      { label: "Message", value: "up to 2048 characters" },
      { label: "Data", value: "up to 4 KB of JSON (a preview is kept beyond that)" },
      { label: "Rate", value: "20 lines per second per function and app instance" },
    ],
    example: `ctx.log.info("order created", { id, total });
ctx.log.error("payment failed", { reason: String(error) });`,
  },
  {
    id: "ctx.locals",
    covers: ["locals"],
    name: "ctx.locals",
    group: G.helpers,
    tag: "Helpers",
    meaning: "A scratch object for this run, shared by middleware and your function. Set a value in a before hook and read it later, for example a start time.",
    signature: ["ctx.locals: Record<string, unknown>"],
    example: `ctx.locals.startedAt = Date.now();
// later, in an after hook:
const took = Date.now() - Number(ctx.locals.startedAt);`,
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
    if (!ctx.user) return ctx.fail(401, "SIGN_IN", "Sign in first.");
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
  ctx.res.header("x-ms", String(Date.now() - Number(ctx.locals.startedAt)));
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
