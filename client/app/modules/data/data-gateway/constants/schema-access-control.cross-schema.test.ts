import { describe, expect, it } from "vitest";
import {
  NUMBER_TO_OPERATOR,
  OPERATOR_TO_NUMBER,
  toCrossSchemaAccessLevel,
} from "@/modules/data/data-gateway/constants/schema-access-control";

describe("cross-schema operator numbers", () => {
  it("maps EXISTS_IN to 15 and back", () => {
    expect(OPERATOR_TO_NUMBER.EXISTS_IN).toBe(15);
    expect(NUMBER_TO_OPERATOR[15]).toBe("EXISTS_IN");
  });

  it("maps NOT_EXISTS_IN to 16 and back", () => {
    expect(OPERATOR_TO_NUMBER.NOT_EXISTS_IN).toBe(16);
    expect(NUMBER_TO_OPERATOR[16]).toBe("NOT_EXISTS_IN");
  });

  it("leaves the existing operator numbers 0-14 unchanged", () => {
    const expected = [
      "EQUAL", "NOT_EQUAL", "GREATER_THAN", "GREATER_THAN_OR_EQUAL", "LESS_THAN",
      "LESS_THAN_OR_EQUAL", "CONTAIN", "NOT_CONTAIN", "IN", "NOT_IN", "START_WITH",
      "END_WITH", "IS_NULL", "IS_NOT_NULL", "REGEX",
    ];
    expected.forEach((key, n) => {
      expect(OPERATOR_TO_NUMBER[key]).toBe(n);
      expect(NUMBER_TO_OPERATOR[n]).toBe(key);
    });
  });
});

describe("toCrossSchemaAccessLevel", () => {
  it.each(["Off", "TenantSchemas", "AllSchemas"])("keeps %s", (level) => {
    expect(toCrossSchemaAccessLevel(level)).toBe(level);
  });

  it.each([undefined, null, "", "off", "allschemas", "Everything", [], 1, {}])(
    "reads %j as Off",
    (value) => {
      expect(toCrossSchemaAccessLevel(value)).toBe("Off");
    },
  );
});
