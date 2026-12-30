import { readFileSync } from "node:fs";
import path from "node:path";
import { describe, expect, it } from "vitest";

// main.tsx renders the app on import, so its markup is checked as source.
const main = readFileSync(path.resolve(__dirname, "../../main.tsx"), "utf8");

describe("main.tsx mounts SchemaDataExportListener", () => {
  it("once, next to DataTransferProvider inside BlocksAppLayout (H5, D10)", () => {
    expect(main.match(/<SchemaDataExportListener \/>/g)).toHaveLength(1);
    expect(main).toMatch(/<DataTransferProvider \/>\s*<SchemaDataExportListener \/>/);
    const layoutStart = main.indexOf("<BlocksAppLayout");
    const layoutEnd = main.indexOf("</BlocksAppLayout>");
    const listener = main.indexOf("<SchemaDataExportListener />");
    expect(listener).toBeGreaterThan(layoutStart);
    expect(listener).toBeLessThan(layoutEnd);
    expect(main).toContain(
      'import { SchemaDataExportListener } from "@/components/schema-data-export";',
    );
  });
});
