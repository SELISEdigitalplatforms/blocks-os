import { describe, expect, it } from "vitest";
import type { IFunctionAppSettings, IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { filterRows, functionRows, invokedBy } from "@/modules/logic/function-app/utils/function-list";

const LIVE = "functions/live.ts";
const DRAFT = "functions/draft.ts";
const PAUSED = "functions/paused.ts";

const settings = (patch: Partial<IFunctionAppSettings> = {}): IFunctionAppSettings => ({
  tenantId: "t1",
  namespace: "fn-t1",
  version: 1,
  config: {},
  secretNames: ["MONGO_URL"],
  pausedFunctions: [],
  webSocketsEnabled: true,
  workflowStepEnabled: true,
  deployedCommitId: "c1",
  previousCommitId: null,
  loginsIssuedAt: null,
  ...patch,
});

const copy: IWorkingCopy = {
  baseCommitId: "c2",
  headCommitId: "c2",
  version: 1,
  behind: false,
  conflicts: [],
  files: [
    { path: LIVE, hash: "1", size: 1, status: "modified" },
    { path: DRAFT, hash: "2", size: 1, status: "added" },
    { path: PAUSED, hash: "3", size: 1, status: "unchanged" },
    { path: ".blocks/functions/draft.json", hash: "4", size: 1, status: "added" },
  ],
};

const snapshot = new Map([
  [LIVE, 'const k = await ctx.secrets.get("STRIPE_KEY");'],
  [DRAFT, "x"],
  [PAUSED, "y"],
  [".blocks/functions/draft.json", JSON.stringify({ triggers: ["action"], actions: ["iam.user.signed_up"] })],
]);

const deployed = new Map([
  [LIVE, "old code"],
  [PAUSED, "y"],
]);

describe("function rows", () => {
  const rows = functionRows(copy, snapshot, deployed, settings({ pausedFunctions: ["paused"] }));
  const byId = Object.fromEntries(rows.map((row) => [row.id, row]));

  it("is Live when deployed, Draft when not, Paused when turned off", () => {
    expect([byId.live.status, byId.draft.status, byId.paused.status]).toEqual(["Live", "Draft", "Paused"]);
  });

  it("flags code that differs from what is live as unpublished changes", () => {
    expect(byId.live.hasUndeployedChanges).toBe(true);
    expect(byId.paused.hasUndeployedChanges).toBe(false);
  });

  it("flags a secret the code reads that functions may not read", () => {
    expect(byId.live.missingSecrets).toEqual(["STRIPE_KEY"]);
  });

  it("names the action a function runs on", () => {
    expect(invokedBy(byId.draft.entry, byId.draft.actions)).toBe("Action · iam.user.signed_up");
  });

  it("filters by status and puts uncommitted functions first", () => {
    expect(filterRows(rows, { search: "", status: "Draft", sort: "" }).map((row) => row.id)).toEqual(["draft"]);
    expect(filterRows(rows, { search: "", status: "", sort: "" }).map((row) => row.id)).toEqual(["draft", "live", "paused"]);
  });
});
