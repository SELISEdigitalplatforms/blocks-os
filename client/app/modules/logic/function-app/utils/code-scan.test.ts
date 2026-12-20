import { describe, expect, it } from "vitest";
import { blockedImports, blockedImportsIn, configNamesIn, missingImportsIn, missingPackageImports, parseErrorLocation, secretNamesIn } from "@/modules/logic/function-app/utils/code-scan";

const FILE = "functions/create-order.ts";
const PRICING = "functions/pricing.ts";

describe("missingImportsIn", () => {
  it("MissingPackage_IsFoundWithItsLineAndNameColumns", () => {
    const code = `import { z } from "zod";\nconst a = 1;\nimport x from '@scope/pkg/deep';`;
    expect(missingImportsIn(FILE, code, {})).toEqual([
      { path: FILE, name: "zod", line: 1, startColumn: 20, endColumn: 23 },
      { path: FILE, name: "@scope/pkg", line: 3, startColumn: 16, endColumn: 26 },
    ]);
  });

  it("InstalledPackages_SdkNodeModulesRelativeAndLibImports_AreNotMissing", () => {
    const code = [
      `import { z } from "zod";`,
      `import type { FnHandler } from "@seliseblocks/client/functions";`,
      `import { createHmac } from "node:crypto";`,
      `import path from "path";`,
      `import { db } from "@lib/db";`,
      `import { a } from "./a";`,
    ].join("\n");
    expect(missingImportsIn(FILE, code, { zod: "3.23.8" })).toEqual([]);
  });

  it("CtxAuthList_IsNotACommonJsRequire", () => {
    expect(missingImportsIn(FILE, `ctx.auth.permissions.includes("profile::read");\nconst x = require("left-pad");`, {}).map((item) => item.name)).toEqual(["left-pad"]);
  });

  it("CommentedImport_IsNotMissing", () => {
    expect(missingImportsIn(FILE, `// import { z } from "zod";\n * import y from "yup";`, {})).toEqual([]);
  });

  it("MultiLineImport_IsFoundOnTheLineOfFrom", () => {
    const code = `import {\n  a,\n  b,\n} from "lodash";`;
    expect(missingImportsIn(FILE, code, {}).map((item) => [item.name, item.line])).toEqual([["lodash", 4]]);
  });
});

describe("missingPackageImports", () => {
  it("OnlySourceFiles_AreScanned_NotSettingsOrPackageJson", () => {
    const files = new Map([
      [FILE, `import a from "left-pad";`],
      [".blocks/functions/create-order.json", `{ "from": "import x from 'nope'" }`],
      ["package.json", `{}`],
    ]);
    expect(missingPackageImports(files, {}).map((item) => item.name)).toEqual(["left-pad"]);
  });
});

describe("parseErrorLocation", () => {
  const paths = [FILE, PRICING, "lib/payments/stripe.ts"];

  it("StackTraceLine_PointsToTheWorkspaceFile", () => {
    expect(parseErrorLocation("at handler (create-order.ts:8:5)", paths)).toEqual({ path: FILE, line: 8, column: 5 });
    expect(parseErrorLocation("at run (/app/functions/pricing.ts:12)", paths)).toEqual({ path: PRICING, line: 12, column: null });
  });

  it("FileOfAnotherPlace_OrUnknownFile_GivesNothing", () => {
    expect(parseErrorLocation("at x (node_modules/zod/lib/index.js:3:9)", paths)).toBeNull();
    expect(parseErrorLocation("failed with no place", paths)).toBeNull();
  });

  it("SameFileNameInTwoFolders_IsNotGuessed", () => {
    expect(parseErrorLocation("at a (stripe.ts:4)", ["lib/a/stripe.ts", "lib/b/stripe.ts"])).toBeNull();
  });

  it("SkipsAnUnknownFile_AndTakesTheNextOneThatIsKnown", () => {
    expect(parseErrorLocation("zod/index.js:1 then pricing.ts:3:1.", paths)).toEqual({ path: PRICING, line: 3, column: 1 });
  });
});

describe("configNamesIn", () => {
  it("DotAndIndexReads_IncludingOptionalChaining_AreFound", () => {
    const code = [`ctx.config.A;`, `ctx.config?.B;`, `ctx.config["C"];`, `ctx.config?.["D"];`, `ctx.config?.['E'];`].join("\n");
    expect(configNamesIn(code)).toEqual(["A", "B", "C", "D", "E"]);
  });

  it("Destructuring_KeepsTheKeyNotTheLocalName_AndSkipsDefaultsAndRest", () => {
    const code = `const { A, B: b, C = "x,y", ...others } = ctx.config;\nlet {\n  D,\n} = ctx.config;`;
    expect(configNamesIn(code)).toEqual(["A", "B", "C", "D"]);
  });

  it("AliasOfCtxConfig_IsFollowedForDotIndexAndDestructuring", () => {
    const code = `const cfg = ctx.config;\ncfg.A;\ncfg?.B;\ncfg["C"];\nconst { D, E: e } = cfg;`;
    expect(configNamesIn(code)).toEqual(["A", "B", "C", "D", "E"]);
  });

  it("ConfigTakenFromCtx_IsFollowedUnderItsLocalName", () => {
    expect(configNamesIn(`const { config } = ctx;\nconfig.A;\nconfig["B"];`)).toEqual(["A", "B"]);
    expect(configNamesIn(`const { config: cfg, secrets } = ctx;\ncfg.A;`)).toEqual(["A"]);
  });

  it("OtherObjects_AreNotCtxConfig", () => {
    const code = `const other = { x: 1 };\nother.A;\nconst { B } = other;\nctx.configs.C;\nconst { D } = ctx.config.nested;\nmyconfig.E;`;
    expect(configNamesIn(code)).toEqual(["nested"]);
  });

  it("LongInputWithoutAMatch_DoesNotHang", () => {
    const code = `const {${" a,".repeat(20000)}`;
    expect(configNamesIn(code)).toEqual([]);
  });

  it("NameBuiltInATemplateLiteral_IsLeftOut", () => {
    const code = "const read = (id: string, key: string) => ctx.config[`${id}.${key}`];\nctx.config[`PLAIN`];\nctx.config[\"send-email.API_URL\"];";
    expect(configNamesIn(code)).toEqual(["PLAIN", "send-email.API_URL"]);
  });
});

describe("secretNamesIn", () => {
  it("GetCalls_IncludingOptionalChaining_AreFound", () => {
    expect(secretNamesIn(`ctx.secrets.get("A");\nctx.secrets?.get('B');\nctx.secrets?.get(\`C\`);`)).toEqual(["A", "B", "C"]);
  });

  it("SecretsTakenFromCtx_AreFollowedUnderTheirLocalName", () => {
    expect(secretNamesIn(`const { secrets } = ctx;\nsecrets.get("A");\nsecrets?.get("B");`)).toEqual(["A", "B"]);
  });

  it("NameBuiltInATemplateLiteral_IsLeftOut", () => {
    expect(secretNamesIn("ctx.secrets.get(`${prefix}-key`);\nctx.secrets.get(\"stripe-key\");")).toEqual(["stripe-key"]);
  });
});

describe("blockedImportsIn", () => {
  it("FlagsRefusedModules_PlainAndWithNodePrefix_WithTheirPlace", () => {
    const code = `import http from "http";\nimport { x } from "node:net";\nconst d = await import("dns/promises");\nimport ok from "zod";\nimport fs from "node:fs";`;
    expect(blockedImportsIn(FILE, code)).toEqual([
      { path: FILE, name: "http", line: 1, startColumn: 19, endColumn: 23 },
      { path: FILE, name: "node:net", line: 2, startColumn: 20, endColumn: 28 },
      { path: FILE, name: "dns/promises", line: 3, startColumn: 25, endColumn: 37 },
    ]);
  });

  it("FlagsTheBundleOnlyBuiltins_AndSkipsComments", () => {
    expect(blockedImportsIn(FILE, `import v8 from "v8";\n// import net from "net";`).map((item) => item.name)).toEqual(["v8"]);
  });

  it("OverFiles_SkipsSettingsFilesAndNonSource", () => {
    const files = new Map([
      [FILE, 'import "tls";'],
      [".blocks/actions.json", 'import "tls"'],
      ["package.json", 'import "tls"'],
    ]);
    expect(blockedImports(files).map((item) => item.path)).toEqual([FILE]);
  });
});
