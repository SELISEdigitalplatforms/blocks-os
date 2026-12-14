import { describe, expect, it } from "vitest";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";

describe("transferErrorBody", () => {
  it("reads the { code, values } body of a refused request", () => {
    expect(
      transferErrorBody({
        status: 409,
        errors: { code: "EXPORT_TOO_LARGE", values: { limit: 10 } },
      }),
    ).toEqual({ code: "EXPORT_TOO_LARGE", values: { limit: 10 } });
    expect(transferErrorBody({ status: 500, errors: { general: "x" } })).toBeNull();
    expect(transferErrorBody(undefined)).toBeNull();
  });
});
