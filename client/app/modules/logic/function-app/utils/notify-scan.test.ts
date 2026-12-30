import { describe, expect, it } from "vitest";
import type { INotificationConfig } from "@/modules/logic/workflow/models/notification-config";
import { notificationNamesIn, notificationProblem, notificationWarnings } from "@/modules/logic/function-app/utils/notify-scan";

const config = (name: string, extra: Partial<INotificationConfig> = {}): INotificationConfig => ({
  name,
  isBuiltIn: false,
  isDisabled: false,
  scope: "project",
  recipients: "owner",
  alsoNamedUsers: false,
  channels: { inApp: true, push: false, offline: false },
  ...extra,
});

const ORDER_SHIPPED = "order-shipped";
const BUILT_IN = "iam-user-updated";

describe("notificationNamesIn", () => {
  it("FindsLiteralNames_InlineAcrossLinesAndThroughASimpleVariable", () => {
    const code = [
      'await ctx.notify({ name: "order-shipped", payload });',
      "await ctx?.notify(\n  {\n    name: 'user-welcome',\n  },\n);",
      "const request: FnNotifyRequest = { name: `stock-low`, namedUserIds: [id] };",
      "await ctx.notify(request);",
      'await ctx.notify({ name: "order-shipped" });',
    ].join("\n");
    expect(notificationNamesIn(code)).toEqual([ORDER_SHIPPED, "stock-low", "user-welcome"]);
  });

  it("SkipsRuntimeNames_CommentsAndOtherCalls", () => {
    const code = [
      "await ctx.notify({ name: `order-${kind}` });",
      "await ctx.notify({ name: kind });",
      "// ctx.notify({ name: 'commented' })",
      "/* ctx.notify({ name: 'blocked' }) */",
      "await ctx.send.function.notify({ name: 'a-send' });",
      "await ctx.notify(unknownVariable);",
    ].join("\n");
    expect(notificationNamesIn(code)).toEqual([]);
  });
});

describe("notification problems", () => {
  const configs = [config(ORDER_SHIPPED), config("quiet", { isDisabled: true }), config(BUILT_IN, { isBuiltIn: true })];

  it("TellsUnknownBuiltInAndDisabled_AndNullForOneThatSends", () => {
    expect(notificationProblem(ORDER_SHIPPED, configs)).toBeNull();
    expect(notificationProblem("missing", configs)).toBe("unknown");
    expect(notificationProblem(BUILT_IN, configs)).toBe("built-in");
    expect(notificationProblem("quiet", configs)).toBe("disabled");
  });

  it("WarningsListOnlyTheNamesThatWillNotSend", () => {
    expect(notificationWarnings([BUILT_IN, "missing", ORDER_SHIPPED, "quiet"], configs)).toEqual([
      { name: BUILT_IN, problem: "built-in" },
      { name: "missing", problem: "unknown" },
      { name: "quiet", problem: "disabled" },
    ]);
  });
});
