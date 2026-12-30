import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative, sep } from "node:path";
import ts from "typescript";
import { describe, expect, it } from "vitest";
import functionApp from "@/modules/logic/i18n/logic.function-app.en.json";
import { CTX_GROUPS, CTX_ITEMS } from "@/modules/logic/function-app/constants/guide-reference";
import { EXAMPLES } from "@/modules/logic/function-app/constants/guide-examples";
import { ERROR_HELP, GENERIC_ERROR_HELP } from "@/modules/logic/function-app/constants/guide-errors";
import { GUIDE_STEPS } from "@/modules/logic/function-app/constants/guide-steps";

/*
 * Keeps the Functions area of the console translatable (user, 2026-12-11: "complete localisation").
 *
 * 1. Text that a person reads is never written into the component: JSX text, the text attributes of a tag (placeholder,
 *    title, aria-label, alt, label) and the text of a toast are translation keys (`t("GROUP.KEY")`, or `tStatic` outside
 *    React). English lives in `modules/logic/i18n/logic.function-app*.en.json`; other languages come from the
 *    localization service per module.
 * 2. Every key written out in the code exists in the English file (`t("X")` with no entry would show the key).
 *
 * Not text: code samples, class names, identifiers, URLs, log lines of the user's own code. A reviewed exception goes
 * into ALLOWED with the reason; the list should stay empty.
 */

const ROOT = join(__dirname, "..");
const SOURCE = /\.tsx?$/;
const TEST = /\.test\.tsx?$/;

const WORDS = /\p{L}{2,}/u;
/** Not words for a person: a translation key, an acronym or HTTP method, a colour, a media type. */
const NOT_TEXT = [/^[A-Z][A-Z0-9_]*(?:\.[A-Z0-9_]+)*$/, /^#[0-9a-f]{3,8}$/i, /^[\w-]+\/[\w.+-]+$/];
const TEXT_ATTRIBUTES = new Set(["placeholder", "title", "aria-label", "aria-description", "aria-placeholder", "alt", "label"]);
const TOAST_CALLS = new Set(["showErrorToast", "showSuccessToast", "showInfoToast", "showWarningToast"]);
/** Object fields that hold text for a person (a table of labels, a hint, a message). */
const TEXT_FIELDS = new Set(["label", "title", "text", "summary", "description", "placeholder", "hint", "tooltip", "message", "plain", "fix", "meaning"]);
const TOAST_FIELDS = new Set(["description", "title", "errors", "message"]);

/** `relative path: text` of reviewed exceptions (never UI words: a product name, a protocol, a file format). */
const ALLOWED = new Set<string>([
  // Mirror of the Functions service's own rule messages (the built-in fallback rules); the console shows its own texts.
  "constants/fn-rules-fallback.ts: lowercase letters, digits and -, max 63",
  "constants/fn-rules-fallback.ts: letters, digits, _ . : -; max 64",
  // Names of the editor colour themes (product names, as in VS Code).
  "components/workbench/state/themes.ts: Light+",
  "components/workbench/state/themes.ts: Solarized Light",
  "components/workbench/state/themes.ts: Dark+",
  "components/workbench/state/themes.ts: Monokai",
  "components/workbench/state/themes.ts: High Contrast Light",
  "components/workbench/state/themes.ts: High Contrast Dark",
]);

const walk = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? walk(path) : [path];
  });

const sources = () => walk(ROOT).filter((path) => SOURCE.test(path) && !TEST.test(path) && !path.includes(`${sep}test-utils${sep}`));

const textOf = (node: ts.Node): string | null => (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node) ? node.text : null);

const attributeText = (node: ts.JsxAttribute): string | null => {
  const value = node.initializer;
  if (!value) return null;
  return ts.isJsxExpression(value) && value.expression ? textOf(value.expression) : textOf(value);
};

const toastText = (node: ts.CallExpression): string[] => {
  const argument = node.arguments[0];
  if (!argument || !ts.isObjectLiteralExpression(argument)) return [];
  return argument.properties.flatMap((property) => {
    if (!ts.isPropertyAssignment(property) || !TOAST_FIELDS.has(property.name.getText())) return [];
    const text = textOf(property.initializer);
    return text === null ? [] : [text];
  });
};

/** The text a person would read that is written into the file (JSX text, text attributes, toast text). */
const hardCodedText = (path: string): string[] => {
  const file = ts.createSourceFile(path, readFileSync(path, "utf8"), ts.ScriptTarget.Latest, true, path.endsWith("x") ? ts.ScriptKind.TSX : ts.ScriptKind.TS);
  const found: string[] = [];
  const visit = (node: ts.Node) => {
    if (ts.isJsxText(node)) found.push(node.text.trim());
    else if (ts.isJsxAttribute(node) && TEXT_ATTRIBUTES.has(node.name.getText())) found.push(attributeText(node) ?? "");
    else if (ts.isPropertyAssignment(node) && TEXT_FIELDS.has(node.name.getText())) found.push(textOf(node.initializer) ?? "");
    else if (ts.isCallExpression(node) && TOAST_CALLS.has(node.expression.getText())) found.push(...toastText(node));
    ts.forEachChild(node, visit);
  };
  visit(file);
  return found.filter((text) => WORDS.test(text) && !NOT_TEXT.some((pattern) => pattern.test(text)));
};

const KEY_CALLS = [
  /\bt\(\s*"([A-Z][A-Z0-9_]*\.[A-Z0-9_.]+)"/g,
  new RegExp(String.raw`tStatic\(\s*FUNCTION_APP_MODULE,\s*"([A-Z][A-Z0-9_]*\.[A-Z0-9_.]+)"`, "g"),
];

const known = new Set(Object.keys(functionApp).map((key) => key.replace(/_(one|other)$/, "")));

describe("Functions area text", () => {
  it("NoJsxTextTextAttributeOrToastIsWrittenIntoTheCode_ItIsATranslationKey", () => {
    const hits = sources().flatMap((path) =>
      hardCodedText(path)
        .map((text) => `${relative(ROOT, path)}: ${text}`)
        .filter((hit) => !ALLOWED.has(hit)),
    );
    expect(hits).toEqual([]);
  });

  it("EveryKeyWrittenInTheCode_HasEnglishText", () => {
    const missing = sources().flatMap((path) => {
      const source = readFileSync(path, "utf8");
      return KEY_CALLS.flatMap((pattern) => [...source.matchAll(pattern)].map((match) => match[1]))
        .filter((key) => !known.has(key))
        .map((key) => `${relative(ROOT, path)}: ${key}`);
    });
    expect(missing).toEqual([]);
  });
});

describe("Guide text", () => {
  const empty = (text: unknown) => typeof text !== "string" || text.trim() === "" || text.startsWith("[ KEY MISSING ]") || /^GUIDE_[A-Z]+\./.test(text);

  it("EveryGroupItemExampleStepAndErrorHasText", () => {
    const texts: unknown[] = [
      ...CTX_GROUPS.map((group) => group.title),
      ...CTX_ITEMS.flatMap((item) => [item.tag, item.meaning, ...(item.limits ?? []).flatMap((limit) => [limit.label, limit.value])]),
      ...EXAMPLES.flatMap((example) => [example.title, example.summary, ...example.notes]),
      ...GUIDE_STEPS.flatMap((step) => [step.title, step.text, step.button]),
      ...[GENERIC_ERROR_HELP, ...Object.values(ERROR_HELP)].flatMap((help) => [help.plain, help.fix]),
    ];
    expect(texts.length).toBeGreaterThan(300);
    expect(texts.filter(empty)).toEqual([]);
  });
});
