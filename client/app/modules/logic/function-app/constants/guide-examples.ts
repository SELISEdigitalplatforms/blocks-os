import type { IFunctionSettings, IMiddlewareSettings } from "@/modules/logic/function-app/types/settings.types";

/**
 * The example gallery. Each example is one function (or one middleware) with its settings file. "Use this example"
 * writes both files in one batch (`utils/example-ops.ts`). Code uses the SDK's own names and needs no package.
 */

/** Where the preview models live in Monaco: not a workspace folder, so they never show up as problems or search hits. */
export const PREVIEW_FOLDER = ".examples";

export type ExampleKind = "function" | "middleware";

export type ExampleCategory = "web" | "schedule" | "event" | "queue" | "websocket" | "middleware";

export const EXAMPLE_CATEGORIES: readonly ExampleCategory[] = ["web", "schedule", "event", "queue", "websocket", "middleware"];

export interface IExample {
  /** Also the default function id or middleware name. */
  id: string;
  kind: ExampleKind;
  title: string;
  /** One plain sentence for the card. */
  summary: string;
  /** How it starts: the filter and the small label on the card. */
  category: ExampleCategory;
  /** What to know before using it (shown in the preview). */
  notes: string[];
  code: string;
  /** Settings file content for a function example. */
  settings?: IFunctionSettings;
  /** Settings file content for a middleware example. */
  middlewareSettings?: IMiddlewareSettings;
  /** Config or secret names the code reads, so the preview can say what to set. */
  needs?: { kind: "config" | "secret"; name: string }[];
}

export const EXAMPLES: readonly IExample[] = [
  {
    id: "orders-api",
    kind: "function",
    title: "REST API with validation",
    summary: "Create and read orders over HTTP, and answer clearly when the input is wrong.",
    category: "web",
    notes: ["Checks the input by hand, so it needs no package.", "Answers 400 with a code and a fix when something is missing."],
    code: `import type { FnHandler } from "@blocks/functions";

interface NewOrder {
  sku?: string;
  qty?: number;
}

const orders: FnHandler<NewOrder> = async (input, ctx) => {
  const collection = ctx.db.collection("orders");
  if (ctx.req.method === "GET") {
    return collection.find({}, { sort: { at: -1 }, limit: 20 });
  }
  if (typeof input.sku !== "string" || input.sku === "") {
    ctx.fail(400, "ORDER_NO_SKU", "Say which product to order.", "Send a text field called sku.");
  }
  if (!Number.isInteger(input.qty) || (input.qty ?? 0) < 1) {
    ctx.fail(400, "ORDER_BAD_QTY", "The quantity must be a whole number of 1 or more.", "Send qty as a number.");
  }
  const { insertedId } = await collection.insertOne({ sku: input.sku, qty: input.qty, at: new Date() });
  ctx.res.status(201);
  return { id: insertedId };
};
export default orders;
`,
    settings: { visibility: "private", triggers: ["http"], routes: [{ method: "GET", path: "/orders" }, { method: "POST", path: "/orders" }] },
  },
  {
    id: "stripe-webhook",
    kind: "function",
    title: "Webhook with signature check",
    summary: "Accept calls from another service only when their signature is right.",
    category: "web",
    notes: ["Public, because the other service has no sign-in. The signature is the check.", "Set the secret WEBHOOK_SECRET first."],
    needs: [{ kind: "secret", name: "WEBHOOK_SECRET" }],
    code: `import type { FnHandler } from "@blocks/functions";
import { createHmac, timingSafeEqual } from "node:crypto";

const webhook: FnHandler = async (_input, ctx) => {
  const secret = await ctx.secret("WEBHOOK_SECRET");
  const body = await ctx.req.text();
  const expected = createHmac("sha256", secret).update(body).digest("hex");
  const given = ctx.req.headers["x-signature"] ?? "";
  const same = given.length === expected.length && timingSafeEqual(Buffer.from(given), Buffer.from(expected));
  if (!same) ctx.fail(401, "WEBHOOK_BAD_SIGNATURE", "The signature does not match.", "Check the shared secret on both sides.");

  const event = JSON.parse(body) as { id: string; type: string };
  ctx.log.info("webhook accepted", { id: event.id, type: event.type });
  return { received: true };
};
export default webhook;
`,
    settings: { visibility: "public", triggers: ["http"], routes: [{ method: "POST", path: "/webhooks/payments" }] },
  },
  {
    id: "daily-report",
    kind: "function",
    title: "Daily report on a schedule",
    summary: "Count yesterday's orders every morning and keep the result.",
    category: "schedule",
    notes: ["Runs every day at 06:00 UTC.", "On the free plan, schedules run when the app is awake.", "Change the time in the settings (cron: minute hour day month weekday)."],
    code: `import type { FnHandler } from "@blocks/functions";

const dailyReport: FnHandler = async (_input, ctx) => {
  const end = new Date();
  end.setUTCHours(0, 0, 0, 0);
  const start = new Date(end.getTime() - 24 * 60 * 60_000);

  const orders = await ctx.db.collection("orders").countDocuments({ at: { $gte: start, $lt: end } });
  await ctx.db.collection("reports").insertOne({ day: start.toISOString().slice(0, 10), orders });
  ctx.log.info("daily report saved", { orders });
  return { orders };
};
export default dailyReport;
`,
    settings: { visibility: "private", triggers: ["schedule"], schedules: [{ cron: "0 6 * * *" }] },
  },
  {
    id: "on-user-signup",
    kind: "function",
    title: "React to a Blocks action",
    summary: "Run your code when something happens in Blocks, such as a new user signing up.",
    category: "event",
    notes: ["Connect the action name in the settings to the event you want.", "The event arrives as the first argument."],
    code: `import type { FnHandler } from "@blocks/functions";

interface SignupEvent {
  userId: string;
  email?: string;
}

const onSignup: FnHandler<SignupEvent> = async (event, ctx) => {
  await ctx.db.collection("welcome").updateOne(
    { userId: event.userId },
    { $setOnInsert: { userId: event.userId, at: new Date() } },
    { upsert: true },
  );
  ctx.log.info("welcome saved", { userId: event.userId, attempt: ctx.trigger.attempt ?? 0 });
};
export default onSignup;
`,
    settings: { visibility: "private", triggers: ["action"], actions: ["user-signed-up"] },
  },
  {
    id: "send-mail-job",
    kind: "function",
    title: "Background job with queue",
    summary: "Answer the caller fast and do the slow work later, safely, even if it is tried twice.",
    category: "queue",
    notes: ["The first function queues the job; the job function has the action trigger.", "The idempotency key stops a second job for the same order.", "This example makes the job function; queue it from another function with ctx.queue.send."],
    code: `import type { FnHandler } from "@blocks/functions";

interface MailJob {
  orderId: string;
}

// Queue it from another function:
//   await ctx.queue.send("send-mail-job", { orderId }, { idempotencyKey: \`mail-\${orderId}\` });
const sendMailJob: FnHandler<MailJob> = async (job, ctx) => {
  const order = await ctx.db.collection("orders").findOne({ _id: ctx.db.objectId(job.orderId) });
  if (!order) {
    ctx.log.warn("order is gone, nothing to send", { orderId: job.orderId });
    return { skipped: true };
  }
  // A failed run is tried again (5 runs with pauses), so keep this safe to repeat.
  ctx.log.info("mail sent", { orderId: job.orderId, attempt: ctx.trigger.attempt ?? 0 });
  return { sent: true };
};
export default sendMailJob;
`,
    settings: { visibility: "private", triggers: ["action"] },
  },
  {
    id: "limited-search",
    kind: "function",
    title: "Rate limit with cache",
    summary: "Let each caller make a few calls a minute, and answer politely after that.",
    category: "web",
    notes: ["Counts calls per caller address in the cache for 60 seconds.", "Change the number in LIMIT_PER_MINUTE."],
    code: `import type { FnHandler } from "@blocks/functions";

const LIMIT_PER_MINUTE = 30;

const limitedSearch: FnHandler = async (_input, ctx) => {
  const calls = await ctx.cache.incr(\`search:\${ctx.req.ip}\`, 1, 60);
  if (calls > LIMIT_PER_MINUTE) {
    ctx.res.header("retry-after", "60");
    ctx.fail(429, "SLOW_DOWN", "Too many searches in a minute.", "Wait a minute and try again.");
  }
  const found = await ctx.db.collection("products").find({ name: ctx.req.query.name ?? "" }, { limit: 10 });
  return { calls, found };
};
export default limitedSearch;
`,
    settings: { visibility: "public", triggers: ["http"], routes: [{ method: "GET", path: "/search" }] },
  },
  {
    id: "chat-room",
    kind: "function",
    title: "Live updates with WebSocket",
    summary: "A chat room: everyone in the room sees each message at once.",
    category: "websocket",
    notes: ["Each browser opens a socket; the function joins it to a channel.", "Messages go to the channel, and the platform relays them to every socket."],
    code: `import type { FnHandler, FnSocketEvent } from "@blocks/functions";

const chatRoom: FnHandler<FnSocketEvent> = async (event, ctx) => {
  const channel = \`room.\${ctx.req.params.room ?? "main"}\`;
  if (event.type === "open") {
    await ctx.socket!.subscribe(channel);
    ctx.socket!.send({ hello: ctx.user?.sub ?? "guest" });
  }
  if (event.type === "message") {
    await ctx.pubsub.publish(channel, { from: ctx.user?.sub ?? "guest", text: event.data });
  }
  if (event.type === "close") {
    ctx.log.info("left the room", { code: event.code });
  }
};
export default chatRoom;
`,
    settings: { visibility: "private", triggers: ["websocket"], routes: [{ method: "GET", path: "/chat/:room" }] },
  },
  {
    id: "require-sign-in",
    kind: "middleware",
    title: "Sign-in check middleware",
    summary: "Stop calls that have no signed-in user, for every function with the tag secured.",
    category: "middleware",
    notes: ["Runs before your functions, so they can trust ctx.user.", "Give a function the tag secured to include it."],
    code: `import type { FnMiddleware } from "@blocks/functions";

const requireSignIn: FnMiddleware = {
  before: (_input, ctx, next) => {
    if (!ctx.user) {
      ctx.fail(401, "SIGN_IN_REQUIRED", "Sign in to use this.", "Send your sign-in token.");
    }
    ctx.locals.startedAt = Date.now();
    next();
  },
};
export default requireSignIn;
`,
    middlewareSettings: { order: 10, phases: ["before"], match: { tags: { any: ["secured"] } } },
  },
  {
    id: "who-am-i",
    kind: "function",
    title: "Call a Blocks API",
    summary: "Read the signed-in person's profile with their own token, and use it in your answer.",
    category: "web",
    notes: ["The endpoint name must be on the project's Blocks API list.", "It uses the caller's token, so the caller must be signed in."],
    code: `import type { FnHandler } from "@blocks/functions";

const whoAmI: FnHandler = async (_input, ctx) => {
  ctx.auth.require("profile::read");
  const { status, body } = await ctx.blocks.call<{ name?: string }>("identity.me");
  if (status !== 200) {
    ctx.fail(502, "PROFILE_FAILED", "Could not read your profile.", "Try again in a moment.");
  }
  return { greeting: \`Hello \${body.name ?? "there"}\` };
};
export default whoAmI;
`,
    settings: { visibility: "private", triggers: ["http"], routes: [{ method: "GET", path: "/me" }] },
  },
  {
    id: "transfer-stock",
    kind: "function",
    title: "Store data with ctx.db + transaction",
    summary: "Move stock between two places so both changes happen, or neither does.",
    category: "web",
    notes: ["Inside the transaction use only tx, never ctx.db.", "A transaction is cancelled after 10 seconds."],
    code: `import type { FnHandler } from "@blocks/functions";

interface Transfer {
  sku: string;
  from: string;
  to: string;
  qty: number;
}

const transferStock: FnHandler<Transfer> = async (input, ctx) => {
  const moved = await ctx.db.transaction(async (tx) => {
    const stock = tx.collection("stock");
    const source = await stock.findOne({ sku: input.sku, place: input.from });
    if (!source || Number(source.count) < input.qty) {
      ctx.fail(409, "NOT_ENOUGH_STOCK", "There is not enough stock to move.", "Move less, or add stock first.");
    }
    await stock.updateOne({ sku: input.sku, place: input.from }, { $inc: { count: -input.qty } });
    await stock.updateOne({ sku: input.sku, place: input.to }, { $inc: { count: input.qty } }, { upsert: true });
    return input.qty;
  });
  ctx.log.info("stock moved", { sku: input.sku, qty: moved });
  return { moved };
};
export default transferStock;
`,
    settings: { visibility: "private", triggers: ["http"], routes: [{ method: "POST", path: "/stock/transfer" }] },
  },
];

export const exampleById = (id: string): IExample | undefined => EXAMPLES.find((example) => example.id === id);

/** Examples whose title, summary or label contain the text (case does not matter). */
export const searchExamples = (text: string): IExample[] => {
  const needle = text.trim().toLowerCase();
  if (!needle) return [...EXAMPLES];
  return EXAMPLES.filter((example) => `${example.title} ${example.summary} ${example.category}`.toLowerCase().includes(needle));
};
