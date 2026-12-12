import { beforeEach, describe, expect, it, vi } from "vitest";

const mocks = vi.hoisted(() => ({
  app: { getWorkspace: vi.fn(), deploy: vi.fn(), saveFile: vi.fn() },
  scm: { saveVersion: vi.fn(), discard: vi.fn(), getLatest: vi.fn() },
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: mocks.app }));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({ functionBeService: mocks.app }));
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: mocks.scm }));

import { discardChanges, getLatest, saveVersion, saveVersionAndDeploy } from "@/modules/logic/function-app/components/scm/scm-actions";
import { StaleDraftError } from "@/modules/logic/function-app/components/scm/scm-logic";

const PRICING = "lib/pricing.ts";
const saved = { committed: true, commit: { id: "c13" }, conflicts: [], version: 9 };

describe("scm actions", () => {
  beforeEach(() => {
    Object.values(mocks.app).forEach((fn) => fn.mockReset());
    Object.values(mocks.scm).forEach((fn) => fn.mockReset());
    mocks.app.getWorkspace.mockResolvedValue({ version: 8 });
  });

  it("SaveAndDeploy_DeploysTheSavedVersion", async () => {
    mocks.scm.saveVersion.mockResolvedValue(saved);
    mocks.app.deploy.mockResolvedValue({ deployId: "d1" });
    const result = await saveVersionAndDeploy("Validate input", 7);
    expect(mocks.scm.saveVersion).toHaveBeenCalledWith("Validate input", 7);
    expect(mocks.app.deploy).toHaveBeenCalledWith("c13");
    expect(result.deploy).toEqual({ deployId: "d1" });
  });

  it("SaveAndDeploy_DeployFailsAfterSave_KeepsTheVersion", async () => {
    mocks.scm.saveVersion.mockResolvedValue(saved);
    const refused = { status: 503, errors: { message: "busy" } };
    mocks.app.deploy.mockRejectedValue(refused);
    const result = await saveVersionAndDeploy("", 7);
    expect(result.saved.commit?.id).toBe("c13");
    expect(result.deploy).toBeNull();
    expect(result.deployError).toBe(refused);
  });

  it("SaveAndDeploy_MergeConflicts_DoNotDeploy", async () => {
    mocks.scm.saveVersion.mockRejectedValue({ status: 409, errors: { committed: false, conflicts: [PRICING], version: 8 } });
    const result = await saveVersionAndDeploy("", 7);
    expect(result.saved).toMatchObject({ committed: false, conflicts: [PRICING] });
    expect(mocks.app.deploy).not.toHaveBeenCalled();
  });

  it("Save_StaleVersion_IsNotSentAgain_ItAsksThePerson", async () => {
    mocks.scm.saveVersion.mockRejectedValue({ status: 409, errors: { code: "FN_CONFLICT" } });
    await expect(saveVersion("x", 7)).rejects.toBeInstanceOf(StaleDraftError);
    expect(mocks.scm.saveVersion).toHaveBeenCalledTimes(1);
  });

  it("Discard_OneFileOrAll", async () => {
    mocks.scm.discard.mockResolvedValue({ version: 8 });
    await discardChanges(7, "lib/a.ts");
    await discardChanges(7, null);
    expect(mocks.scm.discard).toHaveBeenNthCalledWith(1, 7, "lib/a.ts");
    expect(mocks.scm.discard).toHaveBeenNthCalledWith(2, 7, null);
  });

  it("Discard_ARename_DiscardsBothPaths_EachWithTheNewVersion", async () => {
    mocks.scm.discard.mockResolvedValueOnce({ version: 8 }).mockResolvedValueOnce({ version: 9 });
    await expect(discardChanges(7, ["functions/dum.ts", "functions/middleware.ts"])).resolves.toEqual({ version: 9 });
    expect(mocks.scm.discard).toHaveBeenNthCalledWith(1, 7, "functions/dum.ts");
    expect(mocks.scm.discard).toHaveBeenNthCalledWith(2, 8, "functions/middleware.ts");
  });

  it("GetLatest_ReturnsFilesWithConflicts", async () => {
    mocks.scm.getLatest.mockResolvedValue({ version: 9, conflicts: [PRICING] });
    await expect(getLatest(7)).resolves.toEqual({ version: 9, conflicts: [PRICING] });
  });
});
