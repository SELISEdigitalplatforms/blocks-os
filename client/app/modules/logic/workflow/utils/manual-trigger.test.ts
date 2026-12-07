import { describe, expect, it } from "vitest";
import type { NodeCategory, NodeType } from "@/modules/logic/workflow/models/node.model";
import {
  isManualTrigger,
  manualPublishWarning,
  manualRunErrorMessage,
} from "@/modules/logic/workflow/utils/manual-trigger";

const node = (type: NodeType, category: NodeCategory = "trigger") => ({ category, type });

describe("isManualTrigger", () => {
  it("is true only for a trigger of type manual", () => {
    expect(isManualTrigger(node("manual"))).toBe(true);
    expect(isManualTrigger(node("webhook"))).toBe(false);
    expect(isManualTrigger(node("manual", "action"))).toBe(false);
  });
});

describe("manualPublishWarning", () => {
  it("C10: none without a Manual Trigger", () => {
    expect(manualPublishWarning([])).toBe("none");
    expect(manualPublishWarning([node("webhook")])).toBe("none");
    expect(manualPublishWarning([node("manual", "action")])).toBe("none");
  });

  it("H9: some when Manual Triggers sit next to other triggers", () => {
    expect(manualPublishWarning([node("manual"), node("webhook")])).toBe("some");
  });

  it("H10: all when every trigger is a Manual Trigger", () => {
    expect(manualPublishWarning([node("manual")])).toBe("all");
    expect(
      manualPublishWarning([node("manual"), node("manual"), node("setfield", "transform")]),
    ).toBe("all");
  });
});

describe("manualRunErrorMessage", () => {
  it("reads errors.Message, a string, or nothing", () => {
    expect(manualRunErrorMessage({ Message: "The node is not a Manual Trigger" })).toBe(
      "The node is not a Manual Trigger",
    );
    expect(manualRunErrorMessage({ message: "lower" })).toBe("lower");
    expect(manualRunErrorMessage("plain")).toBe("plain");
    expect(manualRunErrorMessage({ Other: "x" })).toBe("");
    expect(manualRunErrorMessage(null)).toBe("");
    expect(manualRunErrorMessage(undefined)).toBe("");
  });
});
