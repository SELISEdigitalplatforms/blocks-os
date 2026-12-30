import type { Monaco } from "@monaco-editor/react";
import { typescriptApi, type MonacoTextModel } from "@/modules/logic/lib/monaco-loader";

/**
 * One code style for every workspace file: 2 spaces, semicolons, one blank-line-free layout. The builder lint has no
 * style rules (it checks types and promises), so formatting only moves whitespace and adds semicolons: it cannot
 * create a lint error. Monaco's own TypeScript adapter sends its options in the wrong letter case (`TabSize`), which the
 * worker ignores and so formats with 4 spaces; the options below are the ones the worker reads.
 */
export const INDENT_SIZE = 2;

const TS_FORMAT_SETTINGS = {
  convertTabsToSpaces: true,
  tabSize: INDENT_SIZE,
  indentSize: INDENT_SIZE,
  indentStyle: 2,
  newLineCharacter: "\n",
  semicolons: "insert",
  insertSpaceAfterCommaDelimiter: true,
  insertSpaceAfterSemicolonInForStatements: true,
  insertSpaceBeforeAndAfterBinaryOperators: true,
  insertSpaceAfterKeywordsInControlFlowStatements: true,
  insertSpaceAfterFunctionKeywordForAnonymousFunctions: true,
  insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces: true,
  insertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis: false,
  insertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets: false,
  insertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces: false,
  placeOpenBraceOnNewLineForControlBlocks: false,
  placeOpenBraceOnNewLineForFunctions: false,
} as const;

export const FORMAT_LANGUAGES = ["typescript", "json"] as const;
export type FormatLanguage = (typeof FORMAT_LANGUAGES)[number];

/** A text change as Monaco takes it. */
export interface IFormatEdit {
  range: { startLineNumber: number; startColumn: number; endLineNumber: number; endColumn: number };
  text: string;
}

interface ITextChange {
  span: { start: number; length: number };
  newText: string;
}

const isOpen = (token: string) => token === "{" || token === "[";
const isClose = (token: string) => token === "}" || token === "]";
const SEPARATORS: Record<string, ((pad: string) => string) | undefined> = {
  ",": (pad) => `,\n${pad}`,
  ":": () => ": ",
};

/**
 * Pretty-prints JSON with 2 spaces. Strings and numbers are copied as written (no number rounding, no key reordering).
 * Text that is not valid JSON, or that holds comments, gives `null`: broken or commented text is never rewritten.
 */
export const formatJson = (text: string): string | null => {
  try {
    JSON.parse(text);
  } catch {
    return null;
  }
  const tokens = text.match(/"(?:[^"\\]|\\.)*"|[{}[\],:]|[^\s{}[\],:"]+/g) ?? [];
  let out = "";
  let depth = 0;
  tokens.forEach((token, index) => {
    const pad = " ".repeat(INDENT_SIZE * (depth + (isOpen(token) ? 1 : 0) - (isClose(token) ? 1 : 0)));
    if (isOpen(token) && isClose(tokens[index + 1] ?? "")) {
      out += token;
    } else if (isOpen(token)) {
      depth++;
      out += `${token}\n${pad}`;
    } else if (isClose(token)) {
      const emptied = isOpen(tokens[index - 1] ?? "");
      depth -= emptied ? 0 : 1;
      out += emptied ? token : `\n${pad}${token}`;
    } else {
      out += SEPARATORS[token]?.(pad) ?? token;
    }
  });
  return text.endsWith("\n") ? `${out}\n` : out;
};

const wholeRange = (model: MonacoTextModel) => model.getFullModelRange();

/** The changes that format the model, or only `range` (TypeScript). JSON is one structure, so it always formats whole. */
export const formatEdits = async (
  monaco: Monaco,
  model: MonacoTextModel,
  range?: { startLineNumber: number; startColumn: number; endLineNumber: number; endColumn: number },
): Promise<IFormatEdit[]> => {
  if (model.getLanguageId() === "json") {
    const formatted = formatJson(model.getValue());
    return formatted === null || formatted === model.getValue() ? [] : [{ range: wholeRange(model), text: formatted }];
  }
  const start = range ? model.getOffsetAt({ lineNumber: range.startLineNumber, column: range.startColumn }) : 0;
  const end = range ? model.getOffsetAt({ lineNumber: range.endLineNumber, column: range.endColumn }) : model.getValueLength();
  const getWorker = await typescriptApi(monaco).getTypeScriptWorker();
  const client = (await getWorker(model.uri)) as {
    getFormattingEditsForRange: (file: string, start: number, end: number, options: unknown) => Promise<ITextChange[]>;
  };
  const changes = await client.getFormattingEditsForRange(model.uri.toString(), start, end, TS_FORMAT_SETTINGS);
  return changes.map((change) => {
    const from = model.getPositionAt(change.span.start);
    const to = model.getPositionAt(change.span.start + change.span.length);
    return {
      range: { startLineNumber: from.lineNumber, startColumn: from.column, endLineNumber: to.lineNumber, endColumn: to.column },
      text: change.newText,
    };
  });
};

let registered = false;

/**
 * Format Document (Shift+Alt+F) and Format Selection (Ctrl+K Ctrl+F) come from Monaco's own actions, which show in the
 * right-click menu and the Command Palette and hide on a read-only editor. They are enabled only while a formatting
 * provider exists for the file's language; the providers below make that certain (they do not depend on a language
 * service chunk having loaded) and give the one code style above. Standalone Monaco uses the newest provider first.
 */
export const registerFormatters = (monaco: Monaco) => {
  if (registered) return;
  registered = true;
  FORMAT_LANGUAGES.forEach((language) => {
    monaco.languages.registerDocumentFormattingEditProvider(language, {
      displayName: "Blocks",
      provideDocumentFormattingEdits: (model: MonacoTextModel) => formatEdits(monaco, model),
    });
    monaco.languages.registerDocumentRangeFormattingEditProvider(language, {
      displayName: "Blocks",
      provideDocumentRangeFormattingEdits: (
        model: MonacoTextModel,
        range: { startLineNumber: number; startColumn: number; endLineNumber: number; endColumn: number },
      ) => formatEdits(monaco, model, range),
    });
  });
};

/** Test hook: forget that the providers were registered. */
export const forgetFormatters = () => {
  registered = false;
};

interface IEditsTarget {
  getModel: () => MonacoTextModel | null;
  executeEdits: (source: string, edits: IFormatEdit[]) => boolean;
}

/**
 * Formats the whole file for a save and returns the text to save, or `null` when nothing changed or the file cannot be
 * formatted (broken JSON, a closed editor, a failed worker). Formatting never blocks a save.
 */
export const formatForSave = async (monaco: Monaco, editor: IEditsTarget): Promise<string | null> => {
  try {
    const model = editor.getModel();
    if (!model || model.isDisposed()) return null;
    const edits = await formatEdits(monaco, model);
    if (edits.length === 0 || model.isDisposed()) return null;
    editor.executeEdits("blocks.formatOnSave", edits);
    return model.getValue();
  } catch {
    return null;
  }
};
