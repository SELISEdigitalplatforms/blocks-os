import { describe, expect, it } from "vitest";
import { functionIdOf } from "./function-permissions";

describe("function app permissions on the IAM role page", () => {
  it("reads the function id only from a permission the function app made", () => {
    expect(functionIdOf({ tags: ["function-app", "function:orders"] })).toBe("orders");
    expect(functionIdOf({ tags: ["function:orders"] })).toBeNull();
  });

  it("ignores a tag that is not a function id (no path tricks in the link)", () => {
    expect(functionIdOf({ tags: ["function-app", "function:../../iam"] })).toBeNull();
  });
});
