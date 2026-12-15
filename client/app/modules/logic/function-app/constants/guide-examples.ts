import { guideKeyPart, guideText, withText } from "@/modules/logic/function-app/utils/guide-text";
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

type ExampleWords = Pick<IExample, "title" | "summary" | "notes">;

/** An example without its texts; `noteCount` says how many `GUIDE_EX.<ID>_NOTE_<n>` lines it has. */
type ExampleDef = Omit<IExample, keyof ExampleWords> & { noteCount: number };

const EXAMPLE_DEFS: readonly ExampleDef[] = [
  {
    id: "orders-api",
    kind: "function",
    category: "web",
    noteCount: 2,
    code: `interface NewOrder {
  sku?: string;
  qty?: number;
}

const orders: FnHandler<NewOrder> = async (input, ctx) => {
  const collection = ctx.db.collection("orders");
  if (ctx.request.method === "GET") {
    return collection.find({}, { sort: { at: -1 }, limit: 20 });
  }
  if (typeof input.sku !== "string" || input.sku === "") {
    ctx.throwError(400, "ORDER_NO_SKU", "Say which product to order.", "Send a text field called sku.");
  }
  if (!Number.isInteger(input.qty) || (input.qty ?? 0) < 1) {
    ctx.throwError(400, "ORDER_BAD_QTY", "The quantity must be a whole number of 1 or more.", "Send qty as a number.");
  }
  const { insertedId } = await collection.insertOne({ sku: input.sku, qty: input.qty, at: new Date() });
  ctx.response.setStatus(201);
  return { id: insertedId };
};
export default orders;
`,
    settings: { visibility: "private", triggers: ["http"], routes: [{ method: "GET", path: "/orders" }, { method: "POST", path: "/orders" }] },
  },
  {
    id: "stripe-webhook",
    kind: "function",
    category: "web",
    noteCount: 2,
    needs: [{ kind: "secret", name: "WEBHOOK_SECRET" }],
    code: `import { createHmac, timingSafeEqual } from "node:crypto";

const webhook: FnHandler = async (_input, ctx) => {
  const secret = await ctx.secrets.get("WEBHOOK_SECRET");
  const body = await ctx.request.text();
  const expected = createHmac("sha256", secret).update(body).digest("hex");
  const given = ctx.request.headers["x-signature"] ?? "";
  const same = given.length === expected.length && timingSafeEqual(Buffer.from(given), Buffer.from(expected));
  if (!same) ctx.throwError(401, "WEBHOOK_BAD_SIGNATURE", "The signature does not match.", "Check the shared secret on both sides.");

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
    category: "schedule",
    noteCount: 3,
    code: `const dailyReport: FnHandler = async (_input, ctx) => {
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
    category: "event",
    noteCount: 3,
    code: `interface SignupEvent {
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
    settings: { visibility: "private", triggers: ["action"], actions: ["iam.user.created"] },
  },
  {
    id: "send-mail-job",
    kind: "function",
    category: "queue",
    noteCount: 3,
    code: `interface MailJob {
  orderId: string;
}

// Queue it from another function:
//   await ctx.queue.add("send-mail-job", { orderId }, { idempotencyKey: \`mail-\${orderId}\` });
const sendMailJob: FnHandler<MailJob> = async (job, ctx) => {
  const order = await ctx.db.collection("orders").findOne({ _id: ctx.db.toObjectId(job.orderId) });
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
    settings: { visibility: "private" },
  },
  {
    id: "limited-search",
    kind: "function",
    category: "web",
    noteCount: 2,
    code: `const LIMIT_PER_MINUTE = 30;

const limitedSearch: FnHandler = async (_input, ctx) => {
  const calls = await ctx.cache.increment(\`search:\${ctx.request.ip}\`, 1, 60);
  if (calls > LIMIT_PER_MINUTE) {
    ctx.response.setHeader("retry-after", "60");
    ctx.throwError(429, "SLOW_DOWN", "Too many searches in a minute.", "Wait a minute and try again.");
  }
  const found = await ctx.db.collection("products").find({ name: ctx.request.query.name ?? "" }, { limit: 10 });
  return { calls, found };
};
export default limitedSearch;
`,
    settings: { visibility: "public", triggers: ["http"], routes: [{ method: "GET", path: "/search" }] },
  },
  {
    id: "chat-room",
    kind: "function",
    category: "websocket",
    noteCount: 2,
    code: `const chatRoom: FnHandler<FnWebSocketEvent> = async (event, ctx) => {
  const channel = \`room.\${ctx.request.params.room ?? "main"}\`;
  if (event.type === "open") {
    await ctx.websocket!.subscribe(channel);
    ctx.websocket!.send({ hello: ctx.user?.sub ?? "guest" });
  }
  if (event.type === "message") {
    await ctx.channels.publish(channel, { from: ctx.user?.sub ?? "guest", text: event.data });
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
    category: "middleware",
    noteCount: 2,
    code: `const requireSignIn: FnMiddleware = {
  before: (_input, ctx, next) => {
    if (!ctx.user) {
      ctx.throwError(401, "SIGN_IN_REQUIRED", "Sign in to use this.", "Send your sign-in token.");
    }
    ctx.state.startedAt = Date.now();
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
    category: "web",
    noteCount: 2,
    code: `const whoAmI: FnHandler = async (_input, ctx) => {
  if (!ctx.auth.permissions.includes("profile::read")) {
    ctx.throwError(403, "PROFILE_FORBIDDEN", "You may not read profiles.", "Ask an admin for the profile::read permission.");
  }
  try {
    const me = await ctx.blocks.iam.me();
    return { greeting: \`Hello \${me.data?.firstName ?? "there"}\` };
  } catch (error) {
    ctx.log.warn("profile read failed", { error: String(error) });
    ctx.throwError(502, "PROFILE_FAILED", "Could not read your profile.", "Try again in a moment.");
  }
};
export default whoAmI;
`,
    settings: { visibility: "private", triggers: ["http"], routes: [{ method: "GET", path: "/me" }] },
  },
  {
    id: "transfer-stock",
    kind: "function",
    category: "web",
    noteCount: 2,
    code: `interface Transfer {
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
      ctx.throwError(409, "NOT_ENOUGH_STOCK", "There is not enough stock to move.", "Move less, or add stock first.");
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

/** The examples; title, summary and notes follow the shown language (`GUIDE_EX.<ID>_TITLE|SUMMARY|NOTE_<n>`). */
export const EXAMPLES: readonly IExample[] = EXAMPLE_DEFS.map(({ noteCount, ...def }) => {
  const key = guideKeyPart(def.id);
  return withText<Omit<IExample, keyof ExampleWords>, ExampleWords>(def, {
    title: () => guideText(`GUIDE_EX.${key}_TITLE`),
    summary: () => guideText(`GUIDE_EX.${key}_SUMMARY`),
    notes: () => Array.from({ length: noteCount }, (_, index) => guideText(`GUIDE_EX.${key}_NOTE_${index + 1}`)),
  });
});

export const exampleById = (id: string): IExample | undefined => EXAMPLES.find((example) => example.id === id);

/** Examples whose title, summary or label contain the text (case does not matter). */
export const searchExamples = (text: string): IExample[] => {
  const needle = text.trim().toLowerCase();
  if (!needle) return [...EXAMPLES];
  return EXAMPLES.filter((example) => `${example.title} ${example.summary} ${example.category}`.toLowerCase().includes(needle));
};
