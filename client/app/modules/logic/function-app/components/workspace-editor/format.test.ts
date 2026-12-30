import { beforeEach, describe, expect, it, vi } from "vitest";
import {
  forgetFormatters,
  formatEdits,
  formatForSave,
  formatJson,
  registerFormatters,
} from "@/modules/logic/function-app/components/workspace-editor/format";

const JSON_LANGUAGE = "json";
const FILE_URI = "file:///a.ts";
const PRETTY = '{\n  "a": 1\n}';
const RANGE = { startLineNumber: 1, startColumn: 1, endLineNumber: 1, endColumn: 1 };

/** A model whose text is `text`; offsets map 1:1 to columns of line 1. */
const fakeModel = (text: string, language: "typescript" | typeof JSON_LANGUAGE = "typescript") => ({
  uri: { toString: () => FILE_URI },
  isDisposed: () => false,
  getLanguageId: () => language,
  getValue: () => text,
  getValueLength: () => text.length,
  getFullModelRange: () => ({ ...RANGE, endColumn: text.length + 1 }),
  getOffsetAt: (position: { column: number }) => position.column - 1,
  getPositionAt: (offset: number) => ({ lineNumber: 1, column: offset + 1 }),
});

const fakeMonaco = (changes: unknown[] = []) => {
  const getFormattingEditsForRange = vi.fn().mockResolvedValue(changes);
  const monaco = {
    languages: {
      registerDocumentFormattingEditProvider: vi.fn(),
      registerDocumentRangeFormattingEditProvider: vi.fn(),
      typescript: { getTypeScriptWorker: async () => async () => ({ getFormattingEditsForRange }) },
    },
  };
  return { monaco: monaco as never, languages: monaco.languages, getFormattingEditsForRange };
};

beforeEach(() => forgetFormatters());

describe("formatJson", () => {
  it("Indents2Spaces_KeepsNumbersAndStringsAsWritten", () => {
    expect(formatJson('{"a":1.0,"b":[1,2],"c":{"d":"x, y: {z}"},"e":[],"f":{}}')).toBe(
      '{\n  "a": 1.0,\n  "b": [\n    1,\n    2\n  ],\n  "c": {\n    "d": "x, y: {z}"\n  },\n  "e": [],\n  "f": {}\n}',
    );
  });

  it("KeepsEscapedQuotesAndTheTrailingNewline", () => {
    expect(formatJson('{"a":"q\\"uote"}\n')).toBe('{\n  "a": "q\\"uote"\n}\n');
  });

  it("ReturnsNull_ForBrokenJson_SoItIsNeverRewritten", () => {
    expect(formatJson('{"a": ')).toBeNull();
  });
});

describe("registerFormatters", () => {
  it("RegistersDocumentAndRangeProviders_ForTypeScriptAndJson_Once", () => {
    const { monaco, languages } = fakeMonaco();
    registerFormatters(monaco);
    registerFormatters(monaco);
    const docLanguages = languages.registerDocumentFormattingEditProvider.mock.calls.map((call) => call[0]);
    const rangeLanguages = languages.registerDocumentRangeFormattingEditProvider.mock.calls.map((call) => call[0]);
    expect(docLanguages).toEqual(["typescript", "json"]);
    expect(rangeLanguages).toEqual(["typescript", "json"]);
  });

  it("TypeScriptProvider_FormatsTheModelWithTwoSpaceOptions", async () => {
    const { monaco, languages, getFormattingEditsForRange } = fakeMonaco([{ span: { start: 3, length: 1 }, newText: "  " }]);
    registerFormatters(monaco);
    const provider = languages.registerDocumentFormattingEditProvider.mock.calls[0][1];
    const edits = await provider.provideDocumentFormattingEdits(fakeModel("if (x)  y"));
    expect(getFormattingEditsForRange).toHaveBeenCalledWith(FILE_URI, 0, 9, expect.objectContaining({ tabSize: 2, indentSize: 2, convertTabsToSpaces: true, semicolons: "insert" }));
    expect(edits).toEqual([{ range: { startLineNumber: 1, startColumn: 4, endLineNumber: 1, endColumn: 5 }, text: "  " }]);
  });

  it("RangeProvider_FormatsOnlyTheSelection", async () => {
    const { monaco, languages, getFormattingEditsForRange } = fakeMonaco();
    registerFormatters(monaco);
    const provider = languages.registerDocumentRangeFormattingEditProvider.mock.calls[0][1];
    await provider.provideDocumentRangeFormattingEdits(fakeModel("abcdefgh"), { startLineNumber: 1, startColumn: 3, endLineNumber: 1, endColumn: 6 });
    expect(getFormattingEditsForRange).toHaveBeenCalledWith(FILE_URI, 2, 5, expect.anything());
  });

  it("JsonProvider_ReplacesTheWholeDocument_AndSkipsAlreadyFormattedOrBrokenText", async () => {
    const { monaco } = fakeMonaco();
    expect(await formatEdits(monaco, fakeModel('{"a":1}', JSON_LANGUAGE) as never)).toEqual([
      { range: { ...RANGE, endColumn: 8 }, text: PRETTY },
    ]);
    expect(await formatEdits(monaco, fakeModel(PRETTY, JSON_LANGUAGE) as never)).toEqual([]);
    expect(await formatEdits(monaco, fakeModel("{oops", JSON_LANGUAGE) as never)).toEqual([]);
  });
});

describe("formatForSave", () => {
  const editorOf = (model: ReturnType<typeof fakeModel>, formattedText: string) => ({
    getModel: () => model as never,
    executeEdits: vi.fn(() => {
      model.getValue = () => formattedText;
      return true;
    }),
  });

  it("AppliesTheEditsToTheModel_AndReturnsTheFormattedText", async () => {
    const { monaco } = fakeMonaco();
    const model = fakeModel('{"a":1}', JSON_LANGUAGE);
    const editor = editorOf(model, PRETTY);
    expect(await formatForSave(monaco, editor)).toBe(PRETTY);
    expect(editor.executeEdits).toHaveBeenCalledWith("blocks.formatOnSave", expect.any(Array));
  });

  it("ReturnsNull_WhenNothingChangesOrTheWorkerFails_SoSaveGoesOn", async () => {
    const { monaco } = fakeMonaco();
    const formatted = editorOf(fakeModel(PRETTY, JSON_LANGUAGE), "");
    expect(await formatForSave(monaco, formatted)).toBeNull();
    expect(formatted.executeEdits).not.toHaveBeenCalled();

    const broken = { languages: { typescript: { getTypeScriptWorker: async () => Promise.reject(new Error("worker")) } } } as never;
    expect(await formatForSave(broken, editorOf(fakeModel("let a=1"), ""))).toBeNull();
    expect(await formatForSave(monaco, { getModel: () => null, executeEdits: vi.fn() })).toBeNull();
  });
});
