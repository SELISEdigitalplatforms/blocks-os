/**
 * Notification configuration names a file sends with `ctx.notify`, found by text: `ctx.notify({ name: "x" })` (also
 * `ctx?.notify`, across lines), or `ctx.notify(request)` with `const request = { name: "x", ... }` in the same file.
 * Names built at run time are not found. The same rule as the build's report (`notifications`); a hint, not a check.
 */
import type { INotificationConfig } from "@/modules/logic/workflow/models/notification-config";

/** The OS page with the project's notification configurations (relative to the environment route). */
export const OS_NOTIFICATION_PATH = "secret-management/notification";

const MAX_NAME = 100;
const QUOTED = String.raw`(['"\x60])([^'"\x60\n]{1,${MAX_NAME}})\1`;
const INLINE = new RegExp(String.raw`\bctx\s*\??\.\s*notify\s*\(\s*\{\s*name\s*:\s*${QUOTED}`, "g");
const BY_VARIABLE = /\bctx\s*\??\.\s*notify\s*\(\s*([A-Za-z_$][\w$]*)\s*\)/g;

/** The text without block comments (a plain scan, no backtracking regex). */
const withoutBlockComments = (text: string) => {
  let result = "";
  let at = 0;
  for (let open = text.indexOf("/*"); open >= 0; open = text.indexOf("/*", at)) {
    result += text.slice(at, open);
    const close = text.indexOf("*/", open + 2);
    if (close < 0) return result;
    at = close + 2;
  }
  return result + text.slice(at);
};

const declaredName = (code: string, variable: string) => {
  const escaped = variable.replaceAll("$", String.raw`\$`);
  // `escaped` is an identifier ([A-Za-z_$][\w$]*) with `$` escaped: literal characters only.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const pattern = new RegExp(String.raw`\b(?:const|let|var)\s+${escaped}\s*(?::[^=;]{1,200})?=\s*\{\s*name\s*:\s*${QUOTED}`);
  return pattern.exec(code)?.[2];
};

/** The names one file sends, trimmed, sorted, without repeats. */
export const notificationNamesIn = (content: string): string[] => {
  const code = withoutBlockComments(content)
    .split("\n")
    .filter((line) => !line.trimStart().startsWith("//"))
    .join("\n");
  const names = new Set<string>();
  for (const match of code.matchAll(INLINE)) names.add(match[2].trim());
  for (const match of code.matchAll(BY_VARIABLE)) {
    const name = declaredName(code, match[1]);
    if (name) names.add(name.trim());
  }
  return [...names].filter((name) => name.length > 0 && !name.includes("${")).sort((a, b) => a.localeCompare(b));
};

/** Why a name cannot send: no such configuration, a built-in one (functions may not send it), or turned off. */
export type NotificationProblem = "unknown" | "built-in" | "disabled";

/** The state of a name against the project's configurations; null = it sends. */
export const notificationProblem = (name: string, configs: readonly INotificationConfig[]): NotificationProblem | null => {
  const config = configs.find((item) => item.name === name);
  if (!config) return "unknown";
  if (config.isBuiltIn) return "built-in";
  return config.isDisabled ? "disabled" : null;
};

export interface INotificationWarning {
  name: string;
  problem: NotificationProblem;
}

/** The names that will not send, each with why (the deploy review shows them; the deploy still goes on). */
export const notificationWarnings = (names: readonly string[], configs: readonly INotificationConfig[]): INotificationWarning[] =>
  names.flatMap((name) => {
    const problem = notificationProblem(name, configs);
    return problem ? [{ name, problem }] : [];
  });
