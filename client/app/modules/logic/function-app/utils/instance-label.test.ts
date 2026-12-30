import { afterEach, describe, expect, it } from "vitest";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { instanceLabel, instanceNumber, rememberInstances } from "@/modules/logic/function-app/utils/instance-label";

const OLDEST = "i-aaaaaaaaaa";
const selectProject = (tenantId: string) => useProjectStore.setState({ selectedProject: { tenantId } } as never);

describe("instance labels", () => {
  afterEach(() => selectProject(""));

  it("SameId_SameNumberInEveryPanel_OldestInstanceFirst", () => {
    selectProject("label-t1");
    rememberInstances([
      { name: "i-bbbbbbbbbb", startedAt: "2026-12-10T10:05:00Z" },
      { name: OLDEST, startedAt: "2026-12-10T10:00:00Z" },
    ]);
    expect(instanceLabel(OLDEST)).toBe("Instance 1");
    expect(instanceLabel("i-bbbbbbbbbb")).toBe("Instance 2");
    expect(instanceNumber(OLDEST)).toBe(1);
    expect(instanceLabel("i-cccccccccc")).toBe("Instance 3");
  });

  it("EachProject_CountsFromOne_AndNoIdGivesNoLabel", () => {
    selectProject("label-t2");
    expect(instanceLabel("i-dddddddddd")).toBe("Instance 1");
    expect(instanceLabel(null)).toBe("");
  });
});
