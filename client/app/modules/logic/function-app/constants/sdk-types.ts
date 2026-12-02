/**
 * The typed SDK for Monaco: the declarations of `@blocks/functions` (copied from blocks-functions
 * `packages/sdk/src/index.ts`, JSDoc and limits included), so `ctx.` completion and hover docs work in every
 * workspace file. Names are the SDK's own; when the SDK changes, copy it here again (a test checks that every
 * `ctx` member is in the reference).
 */
export const SDK_MODULE_NAME = "@blocks/functions";

/** Virtual file name Monaco keeps the declarations under. */
export const SDK_LIB_URI = "file:///node_modules/@blocks/functions/index.d.ts";

export const SDK_DECLARATIONS = `declare module "@blocks/functions" {
  /**
   * Public types for Blocks function authors.
   *
   * Function, middleware, lib and init files are TypeScript (\`.ts\`) and type checked strictly. Migrated code that is not
   * typed yet may start with \`// @ts-nocheck\` on its first line (no type errors, still scanned and bundled).
   *
   * \`\`\`ts
   * import type { FnHandler } from '@blocks/functions';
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
   * await ctx.cache.incr('views', 1, 3600);
   * await ctx.queue.send('send-mail', { orderId: insertedId }, { idempotencyKey: \`mail-\${String(insertedId)}\` });
   * await ctx.schedule.at(Date.now() + 60_000, 'reminder', { orderId: insertedId });
   * await ctx.pubsub.publish('orders', { id: insertedId });
   * const me = await ctx.blocks.call('identity.me'); // endpoint name from the project's Blocks API list
   * \`\`\`
   *
   * A \`websocket\` function gets \`{ type: 'open' | 'message' | 'close' }\` events and \`ctx.socket\`:
   *
   * \`\`\`ts
   * const chat: FnHandler<FnSocketEvent> = async (event, ctx) => {
   *   if (event.type === 'open') await ctx.socket!.subscribe(\`room.\${ctx.req.params.room}\`);
   *   if (event.type === 'message') await ctx.pubsub.publish(\`room.\${ctx.req.params.room}\`, { text: event.data });
   * };
   * \`\`\`
   */

  /** Error codes the platform answers with. Functions may use their own codes with \`ctx.fail\`. */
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
    | 'FN_CALL_DEPTH'
    | 'FN_MIDDLEWARE_TIMEOUT'
    | 'FN_RESOURCE_TIMEOUT'
    | 'FN_RESOURCE_BUSY'
    | 'FN_RESOURCE_ERROR'
    | 'FN_CACHE_INVALID'
    | 'FN_SECRET_NOT_FOUND'
    | 'FN_SECRET_INVALID'
    | 'FN_WORKFLOW_INVALID'
    | 'FN_IPC_TOO_LARGE'
    | 'FN_IPC_UNKNOWN_OP'
    | 'FN_IPC_BAD_MESSAGE'
    | 'FN_DB_INVALID'
    | 'FN_DB_FORBIDDEN'
    | 'FN_DB_UNAVAILABLE'
    | 'FN_DB_TOO_LARGE'
    | 'FN_DB_TX_EXPIRED'
    | 'FN_DB_DUPLICATE_KEY'
    | 'FN_PUBSUB_INVALID'
    | 'FN_QUEUE_INVALID'
    | 'FN_BLOCKS_INVALID'
    | 'FN_BLOCKS_NOT_ALLOWED'
    | 'FN_ERROR';

  /** Body of every error answer. */
  export interface FnErrorBody {
    code: string;
    message: string;
    /** What the caller can do about it. */
    fix: string;
    requestId: string;
  }

  /** Verified claims of the caller's token. */
  export type FnUser = Readonly<Record<string, unknown>> & { readonly sub?: string };

  /** The incoming HTTP request, without platform headers (key, authorization, proxy and trace headers). */
  export interface FnRequest {
    readonly method: string;
    /** Path after \`/api/fn/{functionId}\`, or the full declared route path. */
    readonly path: string;
    readonly params: Readonly<Record<string, string>>;
    readonly query: Readonly<Record<string, string>>;
    readonly headers: Readonly<Record<string, string>>;
    readonly ip: string;
    json<T = unknown>(): Promise<T>;
    text(): Promise<string>;
    formData(): Promise<FormData>;
  }

  /** Cookie options for \`ctx.res.cookie\`. */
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
    status(code: number): FnResponse;
    header(name: string, value: string): FnResponse;
    cookie(name: string, value: string, options?: FnCookieOptions): FnResponse;
  }

  /** Structured log. Lines are JSON with tenant, function and request ids; secret-like values are redacted. */
  export interface FnLog {
    info(message: string, data?: Record<string, unknown>): void;
    warn(message: string, data?: Record<string, unknown>): void;
    error(message: string, data?: Record<string, unknown>): void;
  }

  /** Tenant cache. Keys up to 256 chars, values JSON up to 512 KB, TTL 1..604800 seconds. */
  export interface FnCache {
    get<T = unknown>(key: string): Promise<T | null>;
    set(key: string, value: unknown, ttlSeconds: number): Promise<void>;
    /** Returns true when a key was removed. */
    del(key: string): Promise<boolean>;
    /** Adds \`by\` (integer) to a number and returns the new value. A new key gets the TTL; an existing TTL is kept. */
    incr(key: string, by: number, ttlSeconds: number): Promise<number>;
    /** Sets a new TTL. Returns false when the key does not exist. */
    expire(key: string, ttlSeconds: number): Promise<boolean>;
    /** Reads up to 100 keys at once; missing keys are null. */
    mget<T = unknown>(keys: string[]): Promise<(T | null)[]>;
  }

  /** A document of the tenant database. \`_id\` is an ObjectId unless you set your own. */
  export type FnDocument = Record<string, unknown>;

  /** An ObjectId (from \`ctx.db.objectId()\` or read from the database). */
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
    /** A new ObjectId, or the one with this 24-char hex text. */
    objectId(hex?: string): FnObjectId;
  }

  /** Publish/subscribe on tenant channels (names: letters, digits, \`_ . : -\`, max 128; messages JSON, max 64 KB). */
  export interface FnPubSub {
    publish(channel: string, message: unknown): Promise<void>;
    /** Listens on a channel of this app instance until the returned function is called. */
    subscribe(channel: string, listener: (message: unknown) => void): Promise<() => Promise<void>>;
  }

  /** Options of a queued run. */
  export interface FnQueueOptions {
    /** Run later (max 30 days). */
    delaySeconds?: number;
    /** Same key = runs at most once successfully (and is sent only once) within 24 h. */
    idempotencyKey?: string;
  }

  /** What \`ctx.queue.send\` / \`ctx.schedule.at\` answer. */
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
    send(functionId: string, payload?: unknown, options?: FnQueueOptions): Promise<FnQueued>;
  }

  /** One-off schedules. Cron schedules are declared in the function config (\`schedules\`). */
  export interface FnSchedule {
    /** Runs \`functionId\` (action trigger) at \`time\` (max 30 days ahead). */
    at(time: Date | number | string, functionId: string, payload?: unknown, options?: { idempotencyKey?: string }): Promise<FnQueued>;
  }

  /** Calls to allow-listed Blocks APIs with the caller's token (the broker holds the URL list). */
  export interface FnBlocks {
    /** \`endpoint\` is a name from the tenant's Blocks API list; \`params\` fill its \`:param\` path segments. */
    call<T = unknown>(
      endpoint: string,
      options?: { params?: Record<string, string>; query?: Record<string, string>; body?: unknown },
    ): Promise<{ status: number; body: T }>;
  }

  /** The WebSocket of a \`websocket\` trigger run. */
  export interface FnSocket {
    readonly id: string;
    /** Sends text, or JSON for objects (max 64 KB). */
    send(data: string | object): void;
    close(code?: number, reason?: string): void;
    /** Relays messages of a tenant channel to this socket (max 20 channels per socket). */
    subscribe(channel: string): Promise<void>;
    unsubscribe(channel: string): Promise<void>;
  }

  /** Input of a \`websocket\` function. */
  export type FnSocketEvent = { type: 'open' } | { type: 'message'; data: string } | { type: 'close'; code: number };

  /** What started the run. */
  export interface FnTrigger {
    type: 'http' | 'action' | 'queue' | 'schedule' | 'websocket';
    /** Inbox entry id (action, queue, schedule). */
    messageId?: string;
    /** 0 on the first run, +1 per retry. */
    attempt?: number;
  }

  /** Permission checks against the caller's token. */
  export interface FnAuth {
    /** Throws 403 FN_FORBIDDEN when the token lacks the permission or role (401 FN_NO_TOKEN without token). */
    require(permission: string): void;
  }

  /** Resources shared by request handlers and init hooks. */
  export interface FnResources {
    readonly tenantId: string;
    /** Non-secret settings of the tenant (read-only). */
    readonly config: Readonly<Record<string, string>>;
    readonly log: FnLog;
    readonly cache: FnCache;
    /** Reads a tenant secret. Throws FN_SECRET_NOT_FOUND when it does not exist. */
    secret(name: string): Promise<string>;
    readonly db: FnDb;
    readonly pubsub: FnPubSub;
    readonly queue: FnQueue;
    readonly schedule: FnSchedule;
  }

  /** Context of one function run. */
  export interface FnContext extends FnResources {
    readonly requestId: string;
    readonly functionId: string;
    readonly req: FnRequest;
    readonly res: FnResponse;
    /** Verified token claims, or null when the call has no token. */
    readonly user: FnUser | null;
    readonly auth: FnAuth;
    readonly trigger: FnTrigger;
    /** Blocks API calls on the caller's behalf (needs a caller token: FN_NO_TOKEN otherwise). */
    readonly blocks: FnBlocks;
    /** The socket of a \`websocket\` run, else null. */
    readonly socket: FnSocket | null;
    /** Values of this run, shared by middleware and the function (e.g. a start time set in \`before\`, read in \`after\`). */
    readonly locals: Record<string, unknown>;
    /** Ends the run with an error answer \`{ code, message, fix, requestId }\`. */
    fail(status: number, code: string, message: string, fix?: string): never;
    /**
     * Calls another function of this app in-process (by id or name; max depth 5),
     * or starts a workflow with \`wf:<workflowId>\` (returns \`{ executionId }\`).
     */
    call<T = unknown>(target: string, payload?: unknown): Promise<T>;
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
   * a listed phase without its hook stops the app at start.
   *
   * \`\`\`ts
   * import type { FnMiddleware } from '@blocks/functions';
   * const audit: FnMiddleware = {
   *   before: (_input, ctx, next) => { ctx.locals.started = Date.now(); next(); },
   *   after: (_result, _input, ctx) => { ctx.res.header('x-ms', String(Date.now() - Number(ctx.locals.started))); },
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
    /** Runs once before the app reports ready. A throw stops the app. */
    onStart?(ctx: FnResources): void | Promise<void>;
    /** Runs once on shutdown, after in-flight requests finished (with a time limit). */
    onStop?(ctx: FnResources): void | Promise<void>;
  }
}
`;
