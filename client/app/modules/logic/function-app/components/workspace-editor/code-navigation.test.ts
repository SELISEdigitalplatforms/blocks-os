import { beforeEach, describe, expect, it, vi } from "vitest";
import {
  forgetNavigation,
  forgetPendingReveals,
  openFileFromEditor,
  registerNavigation,
  RENAME_REJECT,
  revealPending,
} from "@/modules/logic/function-app/components/workspace-editor/code-navigation";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import {
  makeFakeMonaco,
  parseUri,
  type IFakeUri,
} from "@/modules/logic/function-app/test-utils/fake-monaco";

const HELLO_URI = "file:///functions/hello.ts";
const GREET_URI = "file:///lib/greet.ts";
const GREET_PATH = "lib/greet.ts";
const SDK_URI = "file:///node_modules/@seliseblocks/client/functions.d.ts";
const MISSING_URI = "file:///functions/not-loaded.ts";
const WELCOME = "welcome";

const makeEditor = (uri: IFakeUri) => ({
  getModel: () => ({ uri }),
  getRawOptions: () => ({}),
  setSelection: vi.fn(),
  revealRangeInCenterIfOutsideViewport: vi.fn(),
  focus: vi.fn(),
});

describe("a jump to another file", () => {
  beforeEach(() => {
    useEditorStore.getState().reset();
    forgetPendingReveals();
  });

  it("OpensThatFileAsATabOfTheGroupInUse_AndPutsTheCursorThereWhenItsEditorMounts", () => {
    const { monaco } = makeFakeMonaco();
    const source = makeEditor(parseUri(HELLO_URI));

    const handled = openFileFromEditor(monaco as never, source as never, parseUri(GREET_URI), {
      lineNumber: 4,
      column: 14,
    });

    expect(handled).toBe(true);
    const group = useEditorStore.getState().layout.groups[0];
    expect(group.tabs.map((tab) => tab.target)).toEqual([GREET_PATH]);
    expect(group.activeId).toBe("file:lib/greet.ts");

    const mounted = makeEditor(parseUri(GREET_URI));
    revealPending(mounted as never, GREET_PATH);
    expect(mounted.setSelection).toHaveBeenCalledWith({
      startLineNumber: 4,
      startColumn: 14,
      endLineNumber: 4,
      endColumn: 14,
    });
    expect(mounted.focus).toHaveBeenCalled();
  });

  it("ARangeIsSelected_AndAnEditorThatAlreadyShowsTheFileIsUsedAtOnce", () => {
    const { monaco, editors } = makeFakeMonaco();
    const target = makeEditor(parseUri(GREET_URI));
    editors.push(target as never);
    const source = makeEditor(parseUri(HELLO_URI));

    openFileFromEditor(monaco as never, source as never, parseUri(GREET_URI), {
      lineNumber: 2,
      column: 1,
      endLineNumber: 2,
      endColumn: 6,
    });

    expect(target.setSelection).toHaveBeenCalledWith({
      startLineNumber: 2,
      startColumn: 1,
      endLineNumber: 2,
      endColumn: 6,
    });
  });

  it("AJumpIntoTheSdkTypes_GoesNowhere_AndOpensNoTab", () => {
    const { monaco } = makeFakeMonaco();
    const source = makeEditor(parseUri(HELLO_URI));

    const handled = openFileFromEditor(monaco as never, source as never, parseUri(SDK_URI));

    expect(handled).toBe(true);
    expect(useEditorStore.getState().layout.groups[0].tabs).toEqual([]);
  });

  it("AJumpInsideTheSameFile_IsLeftToMonaco", () => {
    const { monaco } = makeFakeMonaco();
    const source = makeEditor(parseUri(HELLO_URI));

    expect(openFileFromEditor(monaco as never, source as never, parseUri(HELLO_URI))).toBe(false);
    expect(useEditorStore.getState().layout.groups[0].tabs).toEqual([]);
  });

  it("AWaitingJumpExpires_SoALaterOpenOfThatFileDoesNotJump", () => {
    vi.useFakeTimers();
    const { monaco } = makeFakeMonaco();
    openFileFromEditor(
      monaco as never,
      makeEditor(parseUri("file:///a.ts")) as never,
      parseUri(GREET_URI),
      { lineNumber: 9, column: 1 },
    );
    vi.advanceTimersByTime(6000);
    const mounted = makeEditor(parseUri(GREET_URI));
    revealPending(mounted as never, GREET_PATH);
    vi.useRealTimers();

    expect(mounted.setSelection).not.toHaveBeenCalled();
  });
});

interface IRenameProvider {
  resolveRenameLocation: (
    model: unknown,
    position: unknown,
  ) => Promise<{ rejectReason?: string; text: string } | undefined>;
  provideRenameEdits: (
    model: unknown,
    position: unknown,
    name: string,
  ) => Promise<
    | { edits: { resource: IFakeUri; textEdit: { text: string } }[]; rejectReason?: string }
    | undefined
  >;
}

/** Monaco with a TypeScript worker that answers rename for a symbol `greet` used in two project files (and, optionally, the SDK). */
const renameSetup = (
  locations: { fileName: string; start: number; prefixText?: string }[],
  canRename = true,
) => {
  const fake = makeFakeMonaco();
  const worker = {
    getRenameInfo: vi.fn(async () => ({
      canRename,
      localizedErrorMessage: "Cannot rename this element.",
      triggerSpan: { start: 0, length: 5 },
    })),
    findRenameLocations: vi.fn(async () =>
      locations.map((item) => ({
        fileName: item.fileName,
        textSpan: { start: item.start, length: 5 },
        prefixText: item.prefixText,
      })),
    ),
  };
  let provider: IRenameProvider | null = null;
  let selector: unknown = null;
  Object.assign(fake.monaco, {
    languages: {
      typescript: { getTypeScriptWorker: async () => async () => worker },
      registerRenameProvider: (given: unknown, value: IRenameProvider) => {
        selector = given;
        provider = value;
      },
    },
  });
  Object.assign(fake.monaco.editor, { registerEditorOpener: vi.fn() });
  forgetNavigation();
  registerNavigation(fake.monaco as never);
  const model = fake.monaco.editor.createModel("greet();", "typescript", parseUri(HELLO_URI));
  Object.assign(model, {
    getOffsetAt: () => 0,
    getPositionAt: (offset: number) => ({ lineNumber: 1, column: offset + 1 }),
    getValueInRange: () => "greet",
    getWordAtPosition: () => ({ word: "greet", startColumn: 1, endColumn: 6 }),
  });
  for (const uri of [GREET_URI, SDK_URI]) {
    const other = fake.monaco.editor.createModel(
      "export const greet = 1;",
      "typescript",
      parseUri(uri),
    );
    Object.assign(other, {
      getPositionAt: (offset: number) => ({ lineNumber: 1, column: offset + 1 }),
    });
  }
  return { fake, model, worker, provider: provider as unknown as IRenameProvider, selector };
};

describe("Rename Symbol", () => {
  it("IsTheOnlyTypeScriptRenameProvider_WhateverOrderTheLanguageServiceLoadsIn", () => {
    const { selector } = renameSetup([]);
    expect(selector).toEqual({ language: "typescript", exclusive: true });
  });

  it("ReturnsOneEditPerPlaceInEveryProjectFile_KeepingShorthandPrefixes", async () => {
    const { provider, model } = renameSetup([
      { fileName: HELLO_URI, start: 0 },
      { fileName: GREET_URI, start: 13, prefixText: "greet: " },
    ]);

    const result = await provider.provideRenameEdits(model, { lineNumber: 1, column: 1 }, WELCOME);

    expect(result?.rejectReason).toBeUndefined();
    expect(result?.edits.map((edit) => [edit.resource.toString(), edit.textEdit.text])).toEqual([
      [HELLO_URI, WELCOME],
      [GREET_URI, "greet: welcome"],
    ]);
  });

  it("IsRefusedForASymbolOfTheSdkOrALibrary_BeforeTheNameIsTyped_AndEditsNothing", async () => {
    const { provider, model } = renameSetup([
      { fileName: HELLO_URI, start: 0 },
      { fileName: SDK_URI, start: 13 },
    ]);

    const located = await provider.resolveRenameLocation(model, { lineNumber: 1, column: 1 });
    const edits = await provider.provideRenameEdits(model, { lineNumber: 1, column: 1 }, WELCOME);

    expect(located?.rejectReason).toBe(RENAME_REJECT.LIBRARY);
    expect(edits).toEqual({ edits: [], rejectReason: RENAME_REJECT.LIBRARY });
  });

  it("IsRefusedWhenAPlaceIsInAFileThatHasNoModel_SoNoFileIsLeftHalfRenamed", async () => {
    const { provider, model } = renameSetup([
      { fileName: HELLO_URI, start: 0 },
      { fileName: MISSING_URI, start: 4 },
    ]);

    const edits = await provider.provideRenameEdits(model, { lineNumber: 1, column: 1 }, WELCOME);

    expect(edits?.rejectReason).toBe(RENAME_REJECT.UNKNOWN_FILE);
    expect(edits?.edits).toEqual([]);
  });

  it("ShowsTheServicesOwnReason_WhenTheSymbolCannotBeRenamed", async () => {
    const { provider, model } = renameSetup([], false);

    const located = await provider.resolveRenameLocation(model, { lineNumber: 1, column: 1 });

    expect(located?.rejectReason).toBe("Cannot rename this element.");
  });
});
