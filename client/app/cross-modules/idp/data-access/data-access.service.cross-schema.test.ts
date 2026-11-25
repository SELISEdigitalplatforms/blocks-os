import { describe, expect, it } from "vitest";
import { crossSchemaAccessLevelOf } from "./data-access.service";

describe("crossSchemaAccessLevelOf", () => {
  it.each(["Off", "TenantSchemas", "AllSchemas"])("reads %s from the schemas", (level) => {
    expect(crossSchemaAccessLevelOf([{ crossSchemaAccessRules: level }])).toBe(level);
  });

  it("reads an empty list as Off", () => {
    expect(crossSchemaAccessLevelOf([])).toBe("Off");
  });

  it("reads missing or undefined schemas and values as Off", () => {
    expect(crossSchemaAccessLevelOf(undefined)).toBe("Off");
    expect(crossSchemaAccessLevelOf([{}])).toBe("Off");
    expect(crossSchemaAccessLevelOf([{ crossSchemaAccessRules: "nonsense" }])).toBe("Off");
  });
});
