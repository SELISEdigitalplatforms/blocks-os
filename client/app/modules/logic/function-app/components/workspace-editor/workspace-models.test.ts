import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  acquireWorkspaceModels,
  BACKGROUND_SAVE_MS,
  isModelFile,
  isOwnedModel,
  modelUriOf,
  settleWorkspaceModels,
  workspacePathOf,
  type IWorkspaceModelIo,
} from "@/modules/logic/function-app/components/workspace-editor/workspace-models";
import { releaseModel } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import { makeFakeMonaco, parseUri } from "@/modules/logic/function-app/test-utils/fake-monaco";

vi.mock("@monaco-editor/react", () => ({ default: () => null, DiffEditor: () => null }));
vi.mock("@/modules/logic/function-app/components/problems/monaco-bridge", () => ({
  installSdkTypes: vi.fn(),
}));

const HELLO = "functions/hello.ts";
const GREET = "lib/greet.ts";
const HELLO_URI = "file:///functions/hello.ts";
const GREET_URI = "file:///lib/greet.ts";
const GREET_SOURCE = "export const greet = 1;";
const FILES = [
  { path: HELLO, hash: "h1" },
  { path: GREET, hash: "h2" },
  { path: "middleware/auth.ts", hash: "h3" },
  { path: "init.ts", hash: "h4" },
  { path: ".blocks/functions/hello.json", hash: "h5" },
  { path: "package.json", hash: "h6" },
];

const makeIo = (texts: Record<string, string> = {}) => {
  const io = {
    read: vi.fn(async (path: string) => texts[path] ?? `// ${path}`),
    save: vi.fn(async () => undefined),
    onSaveError: vi.fn(),
  } satisfies IWorkspaceModelIo;
  return io;
};

describe("which files are models", () => {
  it("ProjectSourceAndSettings_AreModels_PackageJsonAndSdkTypesAreNot", () => {
    expect(FILES.filter((file) => isModelFile(file.path)).map((file) => file.path)).toEqual([
      HELLO,
      GREET,
      "middleware/auth.ts",
      "init.ts",
      ".blocks/functions/hello.json",
    ]);
    expect(isModelFile("functions/types.d.ts")).toBe(false);
    expect(workspacePathOf(parseUri(modelUriOf(GREET)))).toBe(GREET);
    // The SDK types sit under file:///node_modules: they are not project files.
    expect(
      workspacePathOf(parseUri("file:///node_modules/@seliseblocks/client/functions.d.ts")),
    ).toBeNull();
  });
});

describe("workspace models", () => {
  let handle: ReturnType<typeof acquireWorkspaceModels> | null = null;
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => {
    handle?.release();
    handle = null;
    vi.useRealTimers();
  });

  it("CreatesOneModelPerFile_AtTheAddressImportsResolveTo_WithTheRightLanguage", async () => {
    const { monaco, models } = makeFakeMonaco();
    handle = acquireWorkspaceModels(monaco as never, makeIo({ [GREET]: GREET_SOURCE }));
    await handle.sync(FILES);

    expect([...models.keys()].sort((a, b) => a.localeCompare(b))).toEqual([
      "file:///.blocks/functions/hello.json",
      HELLO_URI,
      "file:///init.ts",
      GREET_URI,
      "file:///middleware/auth.ts",
    ]);
    expect(models.get(GREET_URI)?.getValue()).toBe(GREET_SOURCE);
    expect(models.get(GREET_URI)?.language).toBe("typescript");
    expect(models.get("file:///.blocks/functions/hello.json")?.language).toBe("json");
  });

  it("AFileNobodyHasOpen_FollowsTheSavedText_ButOneAnEditorShowsKeepsWhatIsTyped", async () => {
    const { monaco, models, editors } = makeFakeMonaco();
    const io = makeIo({ [HELLO]: "old", [GREET]: "old" });
    handle = acquireWorkspaceModels(monaco as never, io);
    await handle.sync(FILES);
    const shown = models.get(HELLO_URI);
    editors.push({ getModel: () => shown, getRawOptions: () => ({}) });
    shown?.setValue("typed but not saved yet");

    io.read.mockImplementation(async (path: string) => `new ${path}`);
    await handle.sync(FILES.map((file) => ({ ...file, hash: `${file.hash}-next` })));

    expect(models.get(GREET_URI)?.getValue()).toBe("new lib/greet.ts");
    expect(shown?.getValue()).toBe("typed but not saved yet");
  });

  it("ARenameEditInAFileWithNoEditor_IsSavedAsADraftChange_OneSavePerFile", async () => {
    const { monaco, models } = makeFakeMonaco();
    const io = makeIo({
      [HELLO]: "greet();",
      [GREET]: GREET_SOURCE,
    });
    handle = acquireWorkspaceModels(monaco as never, io);
    await handle.sync(FILES);

    models.get(HELLO_URI)?.edit("welcome();");
    models.get(GREET_URI)?.edit("export const welcome = 1;");
    await vi.advanceTimersByTimeAsync(BACKGROUND_SAVE_MS);
    await settleWorkspaceModels();

    expect(io.save).toHaveBeenCalledTimes(2);
    expect(io.save).toHaveBeenCalledWith(HELLO, "welcome();");
    expect(io.save).toHaveBeenCalledWith(GREET, "export const welcome = 1;");
  });

  it("AFileATabIsTypingIn_IsLeftToItsOwnAutosave", async () => {
    const { monaco, models, editors } = makeFakeMonaco();
    const io = makeIo();
    handle = acquireWorkspaceModels(monaco as never, io);
    await handle.sync(FILES);
    const model = models.get(HELLO_URI);
    editors.push({ getModel: () => model, getRawOptions: () => ({}) });

    model?.edit("typed");
    await vi.advanceTimersByTimeAsync(BACKGROUND_SAVE_MS);
    await settleWorkspaceModels();

    expect(io.save).not.toHaveBeenCalled();
  });

  it("ASyncOfTheSavedText_IsNotSavedBack", async () => {
    const { monaco } = makeFakeMonaco();
    const io = makeIo({ [GREET]: "a" });
    handle = acquireWorkspaceModels(monaco as never, io);
    await handle.sync(FILES);
    io.read.mockResolvedValue("b");
    await handle.sync(FILES.map((file) => ({ ...file, hash: `${file.hash}-next` })));
    await vi.advanceTimersByTimeAsync(BACKGROUND_SAVE_MS);
    await settleWorkspaceModels();

    expect(io.save).not.toHaveBeenCalled();
  });

  it("AFailedSave_IsReported_AndNeverBlocksTheNextOne", async () => {
    const { monaco, models } = makeFakeMonaco();
    const io = makeIo();
    io.save.mockRejectedValueOnce(new Error("stale")).mockResolvedValue(undefined);
    handle = acquireWorkspaceModels(monaco as never, io);
    await handle.sync(FILES);

    models.get(HELLO_URI)?.edit("one");
    models.get(GREET_URI)?.edit("two");
    await vi.advanceTimersByTimeAsync(BACKGROUND_SAVE_MS);
    await settleWorkspaceModels();

    expect(io.onSaveError).toHaveBeenCalledTimes(1);
    expect(io.save).toHaveBeenCalledTimes(2);
  });

  it("AFileThatLeavesTheProject_LosesItsModel_UnlessAnEditorStillShowsIt", async () => {
    const { monaco, models, editors } = makeFakeMonaco();
    handle = acquireWorkspaceModels(monaco as never, makeIo());
    await handle.sync(FILES);
    const open = models.get("file:///init.ts");
    editors.push({ getModel: () => open, getRawOptions: () => ({}) });

    await handle.sync(FILES.filter((file) => file.path === HELLO));

    expect(models.has(GREET_URI)).toBe(false);
    expect(open?.isDisposed()).toBe(false);
  });

  it("ModelsStayWhileAnyEditorNeedsThem_AndGoWhenTheLastOneLetsGo", async () => {
    const { monaco, models } = makeFakeMonaco();
    const first = acquireWorkspaceModels(monaco as never, makeIo());
    const second = acquireWorkspaceModels(monaco as never, makeIo());
    await first.sync(FILES);

    first.release();
    expect(models.size).toBe(5);
    first.release(); // a second release of the same handle counts once
    expect(models.size).toBe(5);
    second.release();
    expect(models.size).toBe(0);
  });

  it("TheEditorWrapperDoesNotDisposeAModelTheWorkspaceKeeps_SoASplitOrACloseNeverBlanksNavigation", async () => {
    const { monaco, models } = makeFakeMonaco();
    handle = acquireWorkspaceModels(monaco as never, makeIo());
    await handle.sync(FILES);
    const model = models.get(GREET_URI);
    expect(isOwnedModel(model as never)).toBe(true);

    releaseModel({ editor: { getEditors: () => [] } } as never, model as never);

    expect(model?.isDisposed()).toBe(false);
    handle.release();
    handle = null;
    expect(isOwnedModel(model as never)).toBe(false);
  });
});
