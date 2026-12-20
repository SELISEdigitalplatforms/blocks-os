import { describe, expect, it } from "vitest";
import { releaseModel } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";

const fakeModel = () => {
  const model = {
    disposed: false,
    isDisposed: () => model.disposed,
    dispose: () => {
      model.disposed = true;
    },
  };
  return model;
};
const monacoWith = (editors: { getModel: () => unknown }[]) =>
  ({ editor: { getEditors: () => editors } }) as never;

describe("releaseModel (split editors share one model per file)", () => {
  it("KeepsTheModel_WhileAnotherEditorStillShowsIt", () => {
    const model = fakeModel();
    releaseModel(monacoWith([{ getModel: () => model }]), model);
    expect(model.disposed).toBe(false);
  });

  it("DisposesTheModel_WhenNoEditorShowsItAnymore", () => {
    const model = fakeModel();
    releaseModel(monacoWith([{ getModel: () => fakeModel() }]), model);
    expect(model.disposed).toBe(true);
  });

  it("DoesNothing_WhenTheModelIsAlreadyGone", () => {
    const model = fakeModel();
    model.disposed = true;
    expect(() => releaseModel(monacoWith([]), model)).not.toThrow();
  });
});
