import { describe, expect, it } from "vitest";
import { FALLBACK_RULES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import { isSubscribableActionName } from "@/modules/logic/function-app/utils/action-name";

const rules = FALLBACK_RULES.actions;

describe("isSubscribableActionName (same rule as the OS server)", () => {
  it.each(["iam.user.created", "iam.user.mfa_changed", "fn.order.created", "fn.ping"])("accepts %s", (name) => {
    expect(isSubscribableActionName(name, rules)).toBe(true);
  });

  it.each(["user-signed-up", "fn.", "fn.fn.order", "fn.order_created", "Iam.User"])("refuses %s", (name) => {
    expect(isSubscribableActionName(name, rules)).toBe(false);
  });

  it("uses the served length limit after fn.", () => {
    const hundred = `a.${"b".repeat(98)}`;
    expect(isSubscribableActionName(`fn.${hundred}`, rules)).toBe(true);
    expect(isSubscribableActionName(`fn.${hundred}b`, rules)).toBe(false);
  });
});
