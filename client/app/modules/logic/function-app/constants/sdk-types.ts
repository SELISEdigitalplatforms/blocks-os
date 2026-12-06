/**
 * The typed SDK for Monaco, so `ctx.` completion and hover docs work in every workspace file:
 * - `@seliseblocks/client/functions`: the function author types, copied from blocks-functions
 *   `packages/sdk/src/functions.ts` (JSDoc and limits included). When the SDK changes, copy it here again (a test
 *   checks that every `ctx` member is in the reference).
 * - `@seliseblocks/client`: minimal types of the Blocks client (`ctx.blocks`), from blocks-cli `blocks-client` (types only).
 */
export const SDK_MODULE_NAME = "@seliseblocks/client/functions";

/** Virtual file name Monaco keeps the function types under. */
export const SDK_LIB_URI = "file:///node_modules/@seliseblocks/client/functions.d.ts";

/** Module of the Blocks client types (`ctx.blocks`). */
export const CLIENT_MODULE_NAME = "@seliseblocks/client";

/** Virtual file name Monaco keeps the Blocks client types under. */
export const CLIENT_LIB_URI = "file:///node_modules/@seliseblocks/client/index.d.ts";

export const SDK_DECLARATIONS = `declare module "@seliseblocks/client/functions" {
  /**
   * Types for Blocks function authors. Import them from \`@seliseblocks/client/functions\` (types only, no runtime code):
   *
   * Function, middleware, lib and init files are TypeScript (\`.ts\`) and type checked strictly. Code that is not
   * typed yet may start with \`// @ts-nocheck\` on its first line (no type errors, still scanned and bundled).
   *
   * \`\`\`ts
   * import type { FnHandler } from '@seliseblocks/client/functions';
   * const hello: FnHandler = async (input, ctx) => ({ hello: ctx.user?.sub ?? 'guest' });
   * export default hello;
   * \`\`\`
   *
   * Platform resources (every call goes through the platform; functions never hold a login):
   *
   * \`\`\`ts
   * const orders = ctx.db.collection('orders');
   * const { insertedId } = await orders.insertOne({ item: 'book', at: new Date() });
   * await ctx.db.transaction(async (tx) => { await tx.collection('stock').updateOne({ item: 'book' }, { $inc: { n: -1 } }); });
   * await ctx.cache.increment('views', 1, 3600);
   * await ctx.queue.add('send-mail', { orderId: insertedId }, { idempotencyKey: \`mail-\${String(insertedId)}\` });
   * await ctx.schedule.runAt(Date.now() + 60_000, 'reminder', { orderId: insertedId });
   * await ctx.channels.publish('orders', { id: insertedId });
   * const me = await ctx.blocks.iam.me(); // a ready @seliseblocks/client, called as the caller
   * \`\`\`
   *
   * A \`websocket\` function gets \`{ type: 'open' | 'message' | 'close' }\` events and \`ctx.websocket\`:
   *
   * \`\`\`ts
   * const chat: FnHandler<FnWebSocketEvent> = async (event, ctx) => {
   *   if (event.type === 'open') await ctx.websocket!.subscribe(\`room.\${ctx.request.params.room}\`);
   *   if (event.type === 'message') await ctx.channels.publish(\`room.\${ctx.request.params.room}\`, { text: event.data });
   * };
   * \`\`\`
   */
  import type { BlocksClient } from '@seliseblocks/client';

  /** Error codes the platform answers with. Functions may use their own codes with \`ctx.throwError\`. */
  export type FnErrorCode =
    | 'FN_NO_KEY'
    | 'FN_NO_TOKEN'
    | 'FN_BAD_TOKEN'
    | 'FN_WRONG_TENANT'
    | 'FN_FORBIDDEN'
    | 'FN_NOT_FOUND'
    | 'FN_ROUTE_NOT_FOUND'
    | 'FN_INVALID_INPUT'
    | 'FN_BODY_TOO_LARGE'
    | 'FN_RATE_LIMIT'
    | 'FN_TENANT_DISABLED'
    | 'FN_FUNCTION_PAUSED'
    | 'FN_WEBSOCKETS_OFF'
    | 'FN_MIDDLEWARE_TIMEOUT'
    | 'FN_TIMEOUT'
    | 'FN_RESOURCE_TIMEOUT'
    | 'FN_RESOURCE_BUSY'
    | 'FN_RESOURCE_ERROR'
    | 'FN_CACHE_INVALID'
    | 'FN_SECRET_NOT_FOUND'
    | 'FN_SECRET_INVALID'
    | 'FN_IPC_TOO_LARGE'
    | 'FN_IPC_UNKNOWN_OP'
    | 'FN_IPC_BAD_MESSAGE'
    | 'FN_DB_INVALID'
    | 'FN_DB_FORBIDDEN'
    | 'FN_DB_UNAVAILABLE'
    | 'FN_DB_TOO_LARGE'
    | 'FN_DB_TX_EXPIRED'
    | 'FN_DB_DUPLICATE_KEY'
    | 'FN_CHANNELS_INVALID'
    | 'FN_QUEUE_INVALID'
    | 'FN_BLOCKS_INVALID'
    | 'FN_BLOCKS_UNAVAILABLE'
    | 'FN_FETCH_INVALID'
    | 'FN_FETCH_BLOCKED'
    | 'FN_FETCH_TOO_LARGE'
    | 'FN_FETCH_FAILED'
    | 'FN_FETCH_LOOP'
    | 'FN_SEND_INVALID'
    | 'FN_SEND_LIMIT'
    | 'FN_RUN_GRANT_INVALID'
    | 'FN_RUN_GRANT_REFUSED'
    | 'FN_RUN_GRANT_UNAVAILABLE'
    | 'FN_ACCESS_UNAVAILABLE'
    | 'FN_ERROR';

  /** Body of every error answer. */
  export interface FnErrorBody {
    code: string;
    message: string;
    /** What the caller can do about it. */
    fix: string;
    requestId: string;
  }

  /**
   * Function setting \`access\` (private functions only): which signed-in callers may run it. Checked by the platform for
   * \`http\` and \`websocket\` (upgrade) before \`before\` middleware; a caller that fails gets 403 \`FN_FORBIDDEN\`.
   * Actions, queue and schedule runs have no caller, so the rules do not apply to them. Empty or missing = any
   * signed-in user. Roles are read from the \`roles\` claim and permissions from the \`permissions\` claim (a JSON array,
   * or one string split on spaces and commas); values match exactly.
   */
  export interface FnAccessRules {
    /**
     * The Blocks \`[ProtectedEndPoint]\` check, same logic as Blocks services (e.g. \`fn::orders::create\`, 1 to 256
     * characters). Cannot be combined with the other fields. Order: 1. a signed-in caller (401); 2. quota: a
     * \`ResourceLimits\` row of this resource with \`Limit - Usage <= 0\` answers 429; 3. a \`Permissions\` row (same
     * resource, the token's \`org_id\`, "default" when empty) that lists one of the token's \`roles\`, or whose resource
     * is in the token's \`permissions\` (403 otherwise). Read on every call (no cache). When the check cannot be made the
     * call answers 503 \`FN_ACCESS_UNAVAILABLE\` and the function does not run. OS creates the IAM permission on Save.
     */
    readonly resource?: string;
    /** Max 50, each max 128 characters. */
    readonly roles?: readonly string[];
    /** Max 50, each max 128 characters. */
    readonly permissions?: readonly string[];
    /** \`any\` (default): one of the roles; \`all\`: every role. */
    readonly roleMatch?: 'any' | 'all';
    /** \`any\` (default): one of the permissions; \`all\`: every permission. */
    readonly permissionMatch?: 'any' | 'all';
    /** When both lists are set: \`or\` (default) = either rule passes; \`and\` = both must pass. */
    readonly combine?: 'or' | 'and';
  }

  /** Verified claims of the caller's token. Access rules (\`FnAccessRules\`) were already checked when the run started. */
  export type FnUser = Readonly<Record<string, unknown>> & { readonly sub?: string };

  /** The incoming HTTP request, without platform headers (key, authorization, proxy and trace headers). */
  export interface FnRequest {
    readonly method: string;
    /** Path after \`/api/fn/{functionId}\`, or the full declared route path. */
    readonly path: string;
    readonly params: Readonly<Record<string, string>>;
    readonly query: Readonly<Record<string, string>>;
    readonly headers: Readonly<Record<string, string>>;
    /**
     * The header lines in the order they arrived (names lower case, a repeated header once per line), without the same
     * platform headers. A call that came straight through the platform gateway also keeps the gateway's
     * \`x-forwarded-for\`, \`x-forwarded-proto\`, \`x-forwarded-host\` and \`x-request-id\` lines here (never a caller's own copy
     * on a call between functions).
     */
    readonly headerLines: ReadonlyArray<readonly [string, string]>;
    /** The query string as sent, without \`?\` (\`''\` for none): repeated keys and the exact encoding are kept. */
    readonly rawQuery: string;
    readonly ip: string;
    json<T = unknown>(): Promise<T>;
    text(): Promise<string>;
    /** The body bytes exactly as sent (for signatures over binary bodies). */
    arrayBuffer(): Promise<ArrayBuffer>;
    formData(): Promise<FormData>;
  }

  /** Cookie options for \`ctx.response.setCookie\`. */
  export interface FnCookieOptions {
    maxAge?: number;
    expires?: Date;
    path?: string;
    domain?: string;
    secure?: boolean;
    httpOnly?: boolean;
    sameSite?: 'Strict' | 'Lax' | 'None';
  }

  /** Response settings. CORS and security headers are owned by the platform and cannot be changed. */
  export interface FnResponse {
    /** HTTP status from 200 to 599. */
    setStatus(code: number): FnResponse;
    setHeader(name: string, value: string): FnResponse;
    setCookie(name: string, value: string, options?: FnCookieOptions): FnResponse;
  }

  /**
   * Structured log. Lines are JSON with tenant, function and request ids; secret-like values are redacted.
   * \`debug\` lines go to the pod log only; \`info\`, \`warn\` and \`error\` also go to the monitor.
   */
  export interface FnLog {
    debug(message: string, data?: Record<string, unknown>): void;
    info(message: string, data?: Record<string, unknown>): void;
    warn(message: string, data?: Record<string, unknown>): void;
    error(message: string, data?: Record<string, unknown>): void;
  }

  /** Tenant cache. Keys up to 256 chars, values JSON up to 512 KB, TTL 1..604800 seconds. */
  export interface FnCache {
    get<T = unknown>(key: string): Promise<T | null>;
    set(key: string, value: unknown, ttlSeconds: number): Promise<void>;
    /** Returns true when a key was removed. */
    delete(key: string): Promise<boolean>;
    /** Adds \`by\` (integer) to a number and returns the new value. A new key gets the TTL; an existing TTL is kept. */
    increment(key: string, by: number, ttlSeconds: number): Promise<number>;
    /** Sets a new TTL. Returns false when the key does not exist. */
    setExpiry(key: string, ttlSeconds: number): Promise<boolean>;
    /** Reads up to 100 keys at once; missing keys are null. */
    getMany<T = unknown>(keys: string[]): Promise<(T | null)[]>;
  }

  /** Tenant secrets. */
  export interface FnSecrets {
    /** Reads a tenant secret. Throws FN_SECRET_NOT_FOUND when it does not exist. */
    get(name: string): Promise<string>;
  }

  /** A document of the tenant database. \`_id\` is an ObjectId unless you set your own. */
  export type FnDocument = Record<string, unknown>;

  /** An ObjectId (from \`ctx.db.newObjectId()\`, \`ctx.db.toObjectId(hex)\` or read from the database). */
  export interface FnObjectId {
    toHexString(): string;
  }

  /** Options of \`find\`. \`limit\` defaults to 100 and is capped at 1000. */
  export interface FnFindOptions {
    projection?: Record<string, unknown>;
    sort?: Record<string, 1 | -1>;
    limit?: number;
    skip?: number;
  }

  /** Result of \`updateOne\` / \`updateMany\`. */
  export interface FnUpdateResult {
    matchedCount: number;
    modifiedCount: number;
    upsertedId: unknown;
  }

  /** Index keys: field -> 1, -1, 'text', 'hashed' or '2dsphere' (max 8 fields). */
  export type FnIndexKeys = Record<string, 1 | -1 | 'text' | 'hashed' | '2dsphere'>;

  /** One collection of the tenant database (MongoDB-shaped). Answers are capped at 900 KB. */
  export interface FnCollection<T extends FnDocument = FnDocument> {
    find(filter?: FnDocument, options?: FnFindOptions): Promise<T[]>;
    findOne(filter?: FnDocument, options?: Omit<FnFindOptions, 'limit' | 'skip'>): Promise<T | null>;
    insertOne(doc: FnDocument): Promise<{ insertedId: unknown }>;
    /** Max 1000 documents per call. */
    insertMany(docs: FnDocument[]): Promise<{ insertedIds: unknown[] }>;
    updateOne(filter: FnDocument, update: FnDocument | FnDocument[], options?: { upsert?: boolean }): Promise<FnUpdateResult>;
    updateMany(filter: FnDocument, update: FnDocument | FnDocument[], options?: { upsert?: boolean }): Promise<FnUpdateResult>;
    deleteOne(filter: FnDocument): Promise<{ deletedCount: number }>;
    deleteMany(filter: FnDocument): Promise<{ deletedCount: number }>;
    countDocuments(filter?: FnDocument): Promise<number>;
    /**
     * Aggregation with an allow list of stages. Refused: $out, $merge, $function, $accumulator, $where and
     * stages that read other databases or server state.
     */
    aggregate<R = FnDocument>(pipeline: FnDocument[]): Promise<R[]>;
    /** Creates an index (max 20 per collection). Returns its name. */
    createIndex(keys: FnIndexKeys, options?: { name?: string; unique?: boolean; sparse?: boolean; expireAfterSeconds?: number }): Promise<string>;
  }

  /** Collections, inside or outside a transaction. */
  export interface FnDbScope {
    /** Names: letters, digits, \`_ . -\`, max 120; not \`system.*\`, no \`$\`. */
    collection<T extends FnDocument = FnDocument>(name: string): FnCollection<T>;
  }

  /** The tenant database. */
  export interface FnDb extends FnDbScope {
    /**
     * Runs \`work\` in a transaction: committed when it resolves, aborted when it throws or takes longer than
     * 10 s (FN_DB_TX_EXPIRED). Use only \`tx\` inside, not \`ctx.db\`.
     */
    transaction<R>(work: (tx: FnDbScope) => Promise<R>): Promise<R>;
    /** The ObjectId with this 24-char hex text. Throws FN_DB_INVALID for other text. */
    toObjectId(hex: string): FnObjectId;
    /** A new ObjectId. */
    newObjectId(): FnObjectId;
  }

  /** Tenant channels (names: letters, digits, \`_ . : -\`, max 128; messages JSON, max 64 KB). */
  export interface FnChannels {
    publish(channel: string, message: unknown): Promise<void>;
    /** Listens on a channel of this pod until the returned function is called. */
    subscribe(channel: string, listener: (message: unknown) => void): Promise<() => Promise<void>>;
  }

  /** Options of a queued run. */
  export interface FnQueueOptions {
    /** Run later (max 30 days). */
    delaySeconds?: number;
    /** Same key = runs at most once successfully (and is added only once) within 24 h. */
    idempotencyKey?: string;
  }

  /** What \`ctx.queue.add\` / \`ctx.schedule.runAt\` answer. */
  export interface FnQueued {
    messageId: string;
    /** True when the idempotency key was already used: nothing new was queued. */
    duplicate: boolean;
  }

  /**
   * Background runs of functions with the \`action\` trigger. At least once: failed runs retry with backoff
   * (5 runs), then go to the dead-letter stream. Make handlers safe to run twice, or use an idempotency key.
   */
  export interface FnQueue {
    add(functionId: string, payload?: unknown, options?: FnQueueOptions): Promise<FnQueued>;
  }

  /** One-off schedules. Cron schedules are declared in the function config (\`schedules\`). */
  export interface FnSchedule {
    /** Runs \`functionId\` (action trigger) at \`time\` (max 30 days ahead). */
    runAt(time: Date | number | string, functionId: string, payload?: unknown, options?: { idempotencyKey?: string }): Promise<FnQueued>;
  }

  /** The WebSocket of a \`websocket\` trigger run. */
  export interface FnWebSocket {
    readonly id: string;
    /** Sends text, or JSON for objects (max 64 KB). */
    send(data: string | object): void;
    close(code?: number, reason?: string): void;
    /** Relays messages of a tenant channel to this socket (max 20 channels per socket). */
    subscribe(channel: string): Promise<void>;
    unsubscribe(channel: string): Promise<void>;
  }

  /** Input of a \`websocket\` function. */
  export type FnWebSocketEvent = { type: 'open' } | { type: 'message'; data: string } | { type: 'close'; code: number };

  /** What started the run. */
  export interface FnTrigger {
    type: 'http' | 'action' | 'queue' | 'schedule' | 'websocket';
    /** Inbox entry id (action, queue, schedule). */
    messageId?: string;
    /** 0 on the first run, +1 per retry. */
    attempt?: number;
    /** Who sent the Action (Actions from Blocks only; not for \`ctx.send\` or queue items). Identity facts, no token. */
    sender?: FnActionSender;
  }

  /** The Blocks context of an Action's sender, as Blocks received it. Strings are empty when not known. */
  export interface FnActionSender {
    readonly tenantId: string;
    readonly userId: string;
    readonly organizationId: string;
    readonly roles: readonly string[];
    readonly permissions: readonly string[];
    readonly email: string;
    readonly isAuthenticated: boolean;
    readonly impersonated: boolean;
    readonly applicationDomain: string;
  }

  /**
   * Run grants: a later attempt of a long-running job gets a fresh token of the caller who started it, for up to
   * 2 hours. Hold one while the caller's token is still valid; ask once per later attempt; release it when the job
   * ends. Off unless the platform turned it on (FN_RUN_GRANT_UNAVAILABLE). An Action run of a function with the setting
   * \`actionGrantAttempts\` needs no hold: the platform holds the grant of the Action's sender for run id
   * GUID-of(event id, function id), and attempt 1 gets its token from it too.
   */
  export interface FnRunGrant {
    /** Holds a grant for \`runId\` (unique per job; not a version 5 GUID, kept for Action runs) with this run's caller token, for attempts 2 to \`maxAttempts\` (2 to 10). */
    hold(runId: string, options: { maxAttempts: number }): Promise<{ expiresAt: string }>;
    /** A fresh caller token for attempt \`attempt\` (1 to 10; 1 only for an Action run's grant), once per attempt, in rising order. Never log or store it. */
    token(runId: string, attempt: number): Promise<string>;
    /** Ends the grant of \`runId\` (no error when there is none). */
    release(runId: string): Promise<void>;
  }

  /** Permission checks against the caller's token. */
  export interface FnAuth {
    /** Throws 403 FN_FORBIDDEN when the token lacks the permission or role (401 FN_NO_TOKEN without token). */
    requirePermission(permission: string): void;
  }

  /** Resources shared by request handlers and init hooks. */
  export interface FnResources {
    readonly tenantId: string;
    /** Non-secret settings of the tenant (read-only). */
    readonly config: Readonly<Record<string, string>>;
    readonly log: FnLog;
    readonly cache: FnCache;
    readonly secrets: FnSecrets;
    readonly db: FnDb;
    readonly channels: FnChannels;
    readonly queue: FnQueue;
    readonly schedule: FnSchedule;
  }

  /**
   * Workflow actions this app may send: filled by the generated \`blocks-actions.d.ts\` from \`.blocks/actions.json\`
   * (action name -> payload). Empty without declared actions.
   */
  // eslint-disable-next-line @typescript-eslint/no-empty-object-type -- filled by declaration merging
  export interface FnWorkflowActions {}

  /** Functions this app may start with \`ctx.send.function\` (the ones with the \`action\` trigger); generated like above. */
  // eslint-disable-next-line @typescript-eslint/no-empty-object-type -- filled by declaration merging
  export interface FnFunctionTargets {}

  type UnionToIntersection<U> = (U extends unknown ? (value: U) => void : never) extends (value: infer I) => void ? I : never;

  /** \`'order.created'\` with payload P becomes \`{ order: { created(data: P): Promise<FnSent> } }\`. */
  type DottedSender<K extends string, P> = K extends \`\${infer Head}.\${infer Rest}\` ? { readonly [H in Head]: DottedSender<Rest, P> } : { readonly [N in K]: (data: P) => Promise<FnSent> };

  /** The workflow actions as nested objects, so the editor lists them with a dot. */
  type FnActionName = Extract<keyof FnWorkflowActions, string>;
  export type FnWorkflowSenders = UnionToIntersection<{ [K in FnActionName]: DottedSender<K, FnWorkflowActions[K]> }[FnActionName]>;

  /** What a send returns once the platform accepted it (the workflow or function runs later, in the background). */
  export interface FnSent {
    /** Id of the event (the receiver skips repeats of it). */
    eventId: string;
  }

  /**
   * Starts workflows and functions of this app. Only declared actions and functions with the \`action\` trigger exist
   * here; the platform checks again. \`await\` waits until the platform accepted the send, not until the work ran.
   * Limits: 64 KB of data, 100 sends per run, 20 per second per project, 5 deep (a send from a run started by a send).
   */
  export interface FnSend {
    /** \`ctx.send.workflow.order.created({ orderId })\` sends the action \`fn.order.created\` to workflows. */
    readonly workflow: FnWorkflowSenders;
    /** \`ctx.send.function.notify({ userId })\` starts the function \`notify\` in the background. */
    readonly function: { readonly [F in keyof FnFunctionTargets]: (data: FnFunctionTargets[F]) => Promise<FnSent> };
  }

  /** Context of one function run. */
  export interface FnContext extends FnResources {
    readonly requestId: string;
    readonly functionId: string;
    readonly request: FnRequest;
    readonly response: FnResponse;
    /** Verified token claims, or null when the call has no token. */
    readonly user: FnUser | null;
    /**
     * The caller's raw token (already verified), e.g. to call another API as the caller. Undefined without a caller
     * (actions, queue, schedule, public calls without a token), and for a root admin impersonating the project unless
     * the function setting \`allowImpersonatedToken\` is true. Never log or store it.
     */
    readonly token: string | undefined;
    readonly auth: FnAuth;
    readonly trigger: FnTrigger;
    /**
     * A ready \`@seliseblocks/client\` for this project's Blocks APIs, called as the caller: the caller's token is
     * fetched from the platform only when a call needs it. Runs without a caller (actions, queue, schedule, public
     * calls without a token) call without a token. Without a project Blocks API its calls throw FN_BLOCKS_UNAVAILABLE.
     */
    readonly blocks: BlocksClient;
    /** The socket of a \`websocket\` run, else null. */
    readonly websocket: FnWebSocket | null;
    /** Values of this run, shared by middleware and the function (e.g. a start time set in \`before\`, read in \`after\`). */
    readonly state: Record<string, unknown>;
    /** Starts workflows (declared actions) and functions (with the \`action\` trigger) in the background. */
    readonly send: FnSend;
    /** Fresh caller tokens for later attempts of a job (see FnRunGrant). */
    readonly runGrant: FnRunGrant;
    /** Ends the run with an error answer \`{ code, message, fix, requestId }\`. */
    throwError(status: number, code: string, message: string, fix?: string): never;
  }

  /** A function. The default export of a function file. Return a value (JSON) or a \`Response\`. */
  export type FnHandler<I = unknown, O = unknown> = (input: I, ctx: FnContext) => O | Promise<O>;

  /** Goes on to the next middleware (or the function). \`next(newInput)\` replaces the input. Call it at most once. */
  export type FnNext = (input?: unknown) => void;

  /**
   * \`before\` runs in \`order\` after platform auth. Call \`next()\` to go on; return without calling it to answer
   * right away (the return value is the answer, the function does not run).
   */
  export type FnBeforeHook<I = unknown> = (input: I, ctx: FnContext, next: FnNext) => unknown;

  /** \`after\` (HTTP only) runs in reverse order with the result. Return a new result to replace it, or nothing to keep it. */
  export type FnAfterHook<I = unknown> = (result: unknown, input: I, ctx: FnContext) => unknown;

  /**
   * \`error\` runs when the function or a later middleware throws. Return an answer to recover; return nothing
   * (or throw) to pass the error on. The caller then gets the standard \`{ code, message, fix, requestId }\` answer.
   */
  export type FnErrorHook<I = unknown> = (error: unknown, input: I, ctx: FnContext) => unknown;

  /**
   * A middleware: the default export of a middleware file. The config's \`phases\` says which hooks run;
   * a listed phase without its hook stops the pod at start.
   *
   * \`\`\`ts
   * import type { FnMiddleware } from '@seliseblocks/client/functions';
   * const audit: FnMiddleware = {
   *   before: (_input, ctx, next) => { ctx.state.started = Date.now(); next(); },
   *   after: (_result, _input, ctx) => { ctx.response.setHeader('x-ms', String(Date.now() - Number(ctx.state.started))); },
   *   error: (error, _input, ctx) => { ctx.log.error('failed', { error: String(error) }); },
   * };
   * export default audit;
   * \`\`\`
   */
  export interface FnMiddleware<I = unknown> {
    before?: FnBeforeHook<I>;
    after?: FnAfterHook<I>;
    error?: FnErrorHook<I>;
  }

  /** Init hooks (default export of the app's init file). */
  export interface InitHooks {
    /** Runs once before the pod reports ready. A throw stops the pod. */
    onStart?(ctx: FnResources): void | Promise<void>;
    /** Runs once on shutdown, after in-flight requests finished (with a time limit). */
    onStop?(ctx: FnResources): void | Promise<void>;
  }
}
`;

export const CLIENT_DECLARATIONS = `declare module "@seliseblocks/client" {
  /**
   * Minimal types of the Blocks client (@seliseblocks/client 0.4.0) for the editor: the clients and their methods.
   * Request bodies are loose; the full types are in the package.
   */
  export type BlocksBody = Record<string, unknown>;
  export type BlocksQueryValue = boolean | number | string | ReadonlyArray<boolean | number | string>;
  export type BlocksHttpMethod = "GET" | "POST" | "PUT" | "PATCH" | "DELETE";

  export type BlocksBaseResponse = Record<string, unknown> & { errors?: unknown; isSuccess?: boolean; message?: string };
  export type BlocksQueryResponse<T = unknown> = BlocksBaseResponse & { data?: T };
  export type BlocksQueryListResponse<T = unknown> = BlocksBaseResponse & { data?: T[]; pageNo?: number; pageSize?: number; totalCount?: number };
  export type BlocksUser = Record<string, unknown> & {
    active?: boolean;
    email?: string;
    firstName?: string;
    itemId?: string;
    language?: string;
    lastName?: string;
    permissions?: string[];
    roles?: string[];
  };
  export type BlocksIamListRequest = Record<string, unknown> & { filter?: Record<string, unknown>; pageNo?: number; pageSize?: number; search?: string };

  /** Error of a failed Blocks API call. */
  export declare class BlocksApiError extends Error {
    readonly status: number;
    readonly statusText: string;
    readonly body: unknown;
  }

  /** Error answer of a Blocks function: { code, message, fix, requestId }. */
  export declare class BlocksFunctionError extends BlocksApiError {
    readonly code: string;
    readonly fix: string;
    readonly requestId: string;
  }

  export type BlocksRequestOptions = {
    accessToken?: string;
    auth?: boolean;
    body?: unknown;
    headers?: HeadersInit;
    method?: string;
    query?: Record<string, BlocksQueryValue | undefined>;
    signal?: AbortSignal;
  };

  /** Raw calls to the Blocks API (base URL and x-blocks-key are added). */
  export interface BlocksHttpClient {
    request<T>(path: string, options?: BlocksRequestOptions): Promise<T>;
    send(path: string, options?: BlocksRequestOptions): Promise<Response>;
    external<T = unknown>(url: string, options?: { body?: BodyInit | null; headers?: HeadersInit; method?: string }): Promise<T>;
  }

  export interface BlocksAuthenticationClient {
    accessToken(): Promise<string | undefined>;
    isAuthenticated(): Promise<boolean>;
    userInfo(): Promise<Record<string, unknown>>;
    loginOptions(): Promise<unknown[]>;
    login(request: BlocksBody): Promise<Record<string, unknown>>;
    refresh(request?: BlocksBody): Promise<Record<string, unknown>>;
    logout(request?: BlocksBody): Promise<Record<string, unknown>>;
    signup(request: BlocksBody): Promise<Record<string, unknown>>;
    recover(request: BlocksBody): Promise<Record<string, unknown>>;
    resetPassword(request: BlocksBody): Promise<Record<string, unknown>>;
    changePassword(request: BlocksBody): Promise<Record<string, unknown>>;
    activate(request: BlocksBody): Promise<Record<string, unknown>>;
    json<T>(path: string, options?: BlocksBody): Promise<T>;
  }

  export type BlocksDataCollection<T = Record<string, unknown>> = {
    create(payload: Partial<T>): Promise<unknown>;
    delete(itemId: string, options?: BlocksBody): Promise<unknown>;
    get(itemId: string, options?: BlocksBody): Promise<unknown>;
    list(options?: BlocksBody): Promise<unknown>;
    update(itemId: string, payload: Partial<T>): Promise<unknown>;
  };

  export interface BlocksDataClient {
    /** Items of one data schema (create, get, list, update, delete). */
    collection<T = Record<string, unknown>>(schemaName: string, options?: BlocksBody): BlocksDataCollection<T>;
    graphql(request: { query: string; variables?: Record<string, unknown> } & BlocksBody): Promise<unknown>;
    schemas: {
      list(options?: BlocksBody): Promise<unknown>;
      get(schemaName: string): Promise<unknown>;
      getById(id: string): Promise<unknown>;
    };
    files: {
      get(fileId: string, options?: BlocksBody): Promise<unknown>;
      getMany(request: BlocksBody): Promise<unknown>;
      presignedUploadUrl(request: BlocksBody): Promise<unknown>;
      delete(request: BlocksBody): Promise<unknown>;
      copy(request: BlocksBody): Promise<unknown>;
      move(request: BlocksBody): Promise<unknown>;
      rename(request: BlocksBody): Promise<unknown>;
    };
    directories: {
      create(request: BlocksBody): Promise<unknown>;
      get(directoryId: string): Promise<unknown>;
      update(request: BlocksBody): Promise<unknown>;
      delete(request: BlocksBody): Promise<unknown>;
      move(request: BlocksBody): Promise<unknown>;
    };
  }

  export interface BlocksIAMClient {
    /** The caller's IAM account (roles, permissions, organization). */
    me(): Promise<BlocksQueryResponse<BlocksUser>>;
    updateMe(request: BlocksBody): Promise<BlocksBaseResponse>;
    users: {
      create(request: BlocksBody): Promise<BlocksBaseResponse>;
      update(id: string, request: BlocksBody): Promise<BlocksBaseResponse>;
      deactivate(request: BlocksBody): Promise<BlocksBaseResponse>;
      activate(request: { userId: string; reason: string }): Promise<BlocksBaseResponse>;
      list(request?: BlocksIamListRequest): Promise<BlocksQueryListResponse<BlocksUser>>;
      get(id: string, options?: { organizationId?: string }): Promise<BlocksQueryResponse<BlocksUser>>;
      updateAccess(request: BlocksBody): Promise<BlocksBaseResponse>;
      revokeAccess(request: BlocksBody): Promise<BlocksBaseResponse>;
      exists(email: string): Promise<unknown>;
    };
    roles: {
      create(request: BlocksBody): Promise<BlocksBaseResponse>;
      update(request: BlocksBody): Promise<BlocksBaseResponse>;
      list(request?: BlocksIamListRequest): Promise<BlocksQueryListResponse>;
      get(id: string): Promise<BlocksQueryResponse>;
      assignPermissions(request: BlocksBody): Promise<BlocksBaseResponse>;
    };
    permissions: {
      create(request: BlocksBody): Promise<BlocksBaseResponse>;
      update(id: string, request: BlocksBody): Promise<BlocksBaseResponse>;
      list(request?: BlocksIamListRequest): Promise<BlocksQueryListResponse>;
      get(id: string): Promise<BlocksQueryResponse>;
    };
    organizations: {
      create(request: BlocksBody): Promise<BlocksBaseResponse>;
      update(id: string, request: BlocksBody): Promise<BlocksBaseResponse>;
      list(query?: Record<string, BlocksQueryValue | undefined>): Promise<BlocksQueryListResponse>;
      get(id: string): Promise<BlocksQueryResponse>;
      my(): Promise<BlocksBaseResponse>;
    };
  }

  export interface BlocksLocalizationClient {
    languages(): Promise<unknown[]>;
    modules(): Promise<unknown[]>;
    translations(moduleName: string, language: string): Promise<Record<string, string>>;
    load(language: string, modules: string[]): Promise<Record<string, string>>;
    t(key: string, fallback?: string, options?: { language?: string; moduleName?: string }): string;
  }

  export type BlocksFunctionInvokeOptions = {
    body?: unknown;
    headers?: HeadersInit;
    method?: BlocksHttpMethod;
    path?: string;
    query?: Record<string, BlocksQueryValue | undefined>;
    auth?: boolean;
    signal?: AbortSignal;
  };

  export interface BlocksLogicClient {
    functions: {
      url(target: string, path?: string): string;
      /** Calls a function and answers its body; a function error throws BlocksFunctionError. */
      call<T = unknown>(target: string, options?: BlocksFunctionInvokeOptions): Promise<T>;
      invoke<T = unknown>(target: string, options?: BlocksFunctionInvokeOptions): Promise<{ status: number; headers: Headers; body: T; requestId?: string }>;
      invokeRaw(target: string, options?: BlocksFunctionInvokeOptions): Promise<Response>;
    };
    proxy: {
      url(slug: string, path?: string): string;
      request<T = unknown>(slug: string, options?: BlocksFunctionInvokeOptions): Promise<T>;
      requestRaw(slug: string, options?: BlocksFunctionInvokeOptions): Promise<Response>;
    };
  }

  export interface BlocksMailClient {
    send(request: { to?: string[]; cc?: string[]; bcc?: string[]; purpose?: string; language?: string; bodyDataContext?: Record<string, string>; subjectDataContext?: Record<string, string> } & BlocksBody): Promise<Record<string, unknown>>;
    sendToAny(request: BlocksBody): Promise<Record<string, unknown>>;
  }

  export interface BlocksMfaClient {
    config(): Promise<Record<string, unknown>>;
    generate(request: BlocksBody): Promise<Record<string, unknown>>;
    verify(request: BlocksBody): Promise<Record<string, unknown>>;
  }

  export interface BlocksNotifierClient {
    notify(request: { configurationName: string; denormalizedPayload: string; userIds?: string[]; roles?: string[]; organizationIds?: string[] } & BlocksBody): Promise<Record<string, unknown>>;
    getNotifications(options?: BlocksBody): Promise<Record<string, unknown>>;
    markAllNotificationAsRead(): Promise<Record<string, unknown>>;
    markNotificationAsRead(request: BlocksBody): Promise<Record<string, unknown>>;
  }

  /** A ready Blocks client: one property per Blocks service. */
  export type BlocksClient = {
    auth: BlocksAuthenticationClient;
    config: Readonly<{ apiUrl: string; xBlocksKey: string; appDomain?: string }>;
    data: BlocksDataClient;
    http: BlocksHttpClient;
    iam: BlocksIAMClient;
    localization: BlocksLocalizationClient;
    logic: BlocksLogicClient;
    mail: BlocksMailClient;
    mfa: BlocksMfaClient;
    notifier: BlocksNotifierClient;
  };
}
`;
