import { describe, expect, it } from "vitest";
import { loadProgressOf } from "@/modules/logic/function-app/utils/load-progress";

describe("loadProgressOf", () => {
  it("NoFilesYet_IsTheFilesStep_WhateverTheEditorDoes", () => {
    expect(loadProgressOf(false, "loading").step).toBe("files");
    expect(loadProgressOf(false, "ready").step).toBe("files");
  });

  it("FilesIn_EditorChunkStillLoading_IsTheEditorStep", () => {
    expect(loadProgressOf(true, "loading").step).toBe("editor");
  });

  it("FilesIn_EditorReadyOrNeverStarted_IsReady", () => {
    expect(loadProgressOf(true, "ready")).toMatchObject({ step: "ready", value: 100 });
    expect(loadProgressOf(true, "idle").step).toBe("ready");
  });

  it("Steps_GrowOnly_SoTheBarNeverGoesBack", () => {
    const values = [loadProgressOf(false, "loading"), loadProgressOf(true, "loading"), loadProgressOf(true, "ready")].map((item) => item.value);
    expect(values).toEqual([...values].sort((a, b) => a - b));
  });
});
