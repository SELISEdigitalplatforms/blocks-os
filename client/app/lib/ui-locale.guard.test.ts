import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative, sep } from "node:path";
import { describe, expect, it } from "vitest";

/*
 * Ratchet against language-blind date and number formatting (issue 31).
 *
 * Display formatting must follow the UI language: use `formatUiDate`, `formatUiNumber` or `relativeTimeFromNow`
 * from `@/lib/ui-locale`. The calls that existed when this guard was added are frozen in BASELINE below. The
 * guard fails when a file gains a match (new language-blind formatting) and when a file loses one without its
 * baseline being lowered (stale baseline), so the list only ever shrinks.
 *
 * A reviewed machine format (not shown to users, e.g. `formatToParts` or a time-zone probe) may be added: raise
 * that file's entry in the same PR and end the line with `// machine format: <reason>`.
 *
 * To print the current counts of every file: `PRINT_UI_LOCALE_BASELINE=1 npx vitest run app/lib/ui-locale.guard.test.ts`.
 */

const ROOT = join(__dirname, "..");
const SOURCE = /\.tsx?$/;
const TEST = /\.test\.tsx?$/;
const EXCLUDED_DIRS = new Set(["test-utils", "__mocks__", "node_modules"]);
const EXCLUDED_FILES = new Set(["lib/ui-locale.ts"]);
const COMMENT_LINE = /^\s*(\/\/|\/\*|\*)/;

/** P1: `toLocale(Date|Time)String(` with no locale, `undefined`, `[]` or a literal locale. */
const P1 = /\.toLocale(Date|Time)?String\(\s*(\)|undefined\b|\[\s*\]|["'`])/g;
/** P2: an Intl formatter constructed with no locale, `undefined`, `[]` or a literal locale. */
const P2 = /Intl\.(DateTimeFormat|NumberFormat|RelativeTimeFormat|PluralRules|ListFormat)\(\s*(\)|undefined\b|\[\s*\]|["'`])/g;
/** P3: date-fns display formatters, counted only in files that import them from "date-fns". */
const DATE_FNS_FORMATTERS = new Set([
  "format",
  "formatDistance",
  "formatDistanceStrict",
  "formatDistanceToNow",
  "formatDistanceToNowStrict",
  "formatRelative",
  "intlFormat",
]);
const DATE_FNS_IMPORT = /import\s*(?:type\s*)?\{([^}]*)\}\s*from\s*["']date-fns["'];?/g;

type Counts = { p1: number; p2: number; p3: number };
type Hit = { pattern: keyof Counts; line: number; text: string };

const walk = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return EXCLUDED_DIRS.has(name) ? [] : walk(path);
    return [path];
  });

const countMatches = (pattern: RegExp, line: string) => line.match(pattern)?.length ?? 0;

// A character that makes `name(` part of a longer name or a member call (`x.format(`, e.g. Intl).
const NAME_OR_MEMBER_CHAR = /[\w$.]/;

/** Calls of the imported `formatters` in `line`: `name(` not preceded by a name character or a dot. */
const countFormatterCalls = (formatters: string[], line: string) =>
  formatters.reduce((total, name) => {
    const call = `${name}(`;
    let count = 0;
    for (let at = line.indexOf(call); at >= 0; at = line.indexOf(call, at + call.length)) {
      if (at === 0 || !NAME_OR_MEMBER_CHAR.test(line[at - 1])) count++;
    }
    return total + count;
  }, 0);

/** Names imported from "date-fns" (without aliases: an aliased import is not detected, reviewers catch those). */
const dateFnsFormatters = (source: string): string[] => {
  const names: string[] = [];
  for (const match of source.matchAll(DATE_FNS_IMPORT)) {
    for (const part of match[1].split(",")) {
      const name = part.trim().replace(/^type\s+/, "");
      if (DATE_FNS_FORMATTERS.has(name)) names.push(name);
    }
  }
  return names;
};

const scanFile = (source: string): Hit[] => {
  const formatters = dateFnsFormatters(source);
  // Blank out the import statements, keeping line numbers, so an import line is never counted.
  const body = source.replace(DATE_FNS_IMPORT, (statement) => statement.replace(/[^\n]/g, ""));

  return body.split("\n").flatMap((line, index) => {
    if (COMMENT_LINE.test(line)) return [];
    const hits: Hit[] = [];
    const add = (pattern: keyof Counts, count: number) => {
      for (let i = 0; i < count; i++) hits.push({ pattern, line: index + 1, text: line.trim() });
    };
    add("p1", countMatches(P1, line));
    add("p2", countMatches(P2, line));
    // A call to an imported formatter; `.format(` (a method, e.g. Intl) does not count.
    if (formatters.length > 0) add("p3", countFormatterCalls(formatters, line));
    return hits;
  });
};

const scan = (): Map<string, Hit[]> => {
  const result = new Map<string, Hit[]>();
  for (const file of walk(ROOT)) {
    if (!SOURCE.test(file) || TEST.test(file)) continue;
    const path = relative(ROOT, file).split(sep).join("/");
    if (EXCLUDED_FILES.has(path)) continue;
    const hits = scanFile(readFileSync(file, "utf8"));
    if (hits.length > 0) result.set(path, hits);
  }
  return result;
};

const countsOf = (hits: Hit[]): Counts => ({
  p1: hits.filter((h) => h.pattern === "p1").length,
  p2: hits.filter((h) => h.pattern === "p2").length,
  p3: hits.filter((h) => h.pattern === "p3").length,
});

/**
 * Language-blind formatting calls per file (paths relative to `client/app`), frozen after the issue 31
 * migration. Lower an entry when you remove a call; never raise one for display formatting.
 * Totals when frozen: p1 61, p2 11, p3 16 matches in 54 files.
 */
const BASELINE: Record<string, Counts> = {
  "cross-modules/ai-credits/utils/format.ts": { p1: 0, p2: 1, p3: 0 },
  "cross-modules/ai/components/lmt-query-agent/lmt-query-agent-chat-item.tsx": { p1: 1, p2: 0, p3: 0 },
  "cross-modules/communication/mail/constants/share-organizations.ts": { p1: 0, p2: 1, p3: 0 },
  "cross-modules/data-gateway/pages/data-gateway/data-gateway-contents.tsx": { p1: 0, p2: 1, p3: 0 },
  "cross-modules/idp/authentication/components/identity-provider/identity-provider-entry-item.tsx": { p1: 0, p2: 0, p3: 1 },
  "cross-modules/idp/authentication/components/oidc-client-page/oidc-client-page.tsx": { p1: 0, p2: 0, p3: 1 },
  "cross-modules/idp/authentication/pages/authentication-config/general/certificates/provider-details.tsx": { p1: 1, p2: 0, p3: 0 },
  "cross-modules/idp/iam/components/user-profile-sidebar/user-profile-sidebar.tsx": { p1: 1, p2: 0, p3: 0 },
  "cross-modules/idp/iam/modules/organization-management/organizations/organization-details-tab.tsx": { p1: 1, p2: 0, p3: 0 },
  "cross-modules/idp/iam/pages/organization-detail/organization-detail.tsx": { p1: 1, p2: 0, p3: 0 },
  "cross-modules/lmt/components/date-range-picker.tsx": { p1: 0, p2: 0, p3: 3 },
  "cross-modules/lmt/utils/restore-date-range.ts": { p1: 0, p2: 0, p3: 1 },
  "cross-modules/secrets/components/secret-audit-modal/secret-audit-modal.tsx": { p1: 0, p2: 0, p3: 1 },
  "cross-modules/secrets/components/secret-row/secret-row.tsx": { p1: 0, p2: 0, p3: 1 },
  "cross-modules/webhooks/utils/format.ts": { p1: 0, p2: 1, p3: 0 },
  "modules/data/components/ui-kits/chart/chart.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/data/data-gateway/components/page-bar/publish-control.tsx": { p1: 0, p2: 0, p3: 2 },
  "modules/data/data-gateway/components/schema-fields-validation/rule-value-inputs.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/data/data-gateway/pages/graph-analytics/analytics-date-range-picker.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/data/data-gateway/pages/graph-analytics/graph-analytics-page.tsx": { p1: 0, p2: 0, p3: 1 },
  "modules/data/lib/date-time.ts": { p1: 0, p2: 0, p3: 1 },
  "modules/data/storage/components/file-versions-drawer/file-versions-drawer.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/data/storage/pages/storage-detail/storage-detail.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/components/glossary/glossary-details.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/localization/components/glossary/glossary-table.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/localization/components/modals/glossary/glossary-editor-sheet.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/components/shared/pagination/pagination.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/pages/export-history/export-history.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/localization/pages/key-details/key-details.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/pages/language-table/components/duplicate-keys-chips.tsx": { p1: 3, p2: 0, p3: 0 },
  "modules/localization/pages/language-table/hooks/use-language-table-columns.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/localization/pages/language-table/language-table.tsx": { p1: 9, p2: 0, p3: 0 },
  "modules/localization/pages/language-table/language-table.utils.ts": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/pages/localization-timeline/localization-timeline.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/localization/pages/modules/module-details/module-details.tsx": { p1: 3, p2: 0, p3: 0 },
  "modules/localization/pages/modules/module-table/module-table.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/function-app/pages/playground-page/request/websocket-client.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/function-app/pages/playground-page/use-playground-page.ts": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/functions/utils/format.ts": { p1: 3, p2: 0, p3: 0 },
  "modules/logic/proxy/components/proxy-history-tab.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/proxy/components/proxy-list.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/proxy/components/proxy-logs-tab.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/proxy/components/proxy-rate-limit-card.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/proxy/pages/proxy-details/proxy-details.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/proxy/utils/proxy.utils.ts": { p1: 2, p2: 0, p3: 0 },
  "modules/logic/scheduler/components/schedule-form-dialog/utils.ts": { p1: 0, p2: 0, p3: 1 },
  "modules/logic/scheduler/components/schedule-form/schedule-form.tsx": { p1: 0, p2: 0, p3: 2 },
  "modules/logic/scheduler/utils/timezone.ts": { p1: 0, p2: 6, p3: 0 },
  "modules/logic/workflow/components/workflow-execution/execution-logs-panel.tsx": { p1: 1, p2: 0, p3: 0 },
  "modules/logic/workflow/pages/workflow-details/workflow-details.tsx": { p1: 0, p2: 0, p3: 1 },
  "modules/monitor/components/incident/incident-list.tsx": { p1: 2, p2: 0, p3: 0 },
  "modules/monitor/components/monitor/export/export-report-dialog.tsx": { p1: 0, p2: 1, p3: 0 },
  "pages/lmt/usage.tsx": { p1: 2, p2: 0, p3: 0 },
  "pages/subscription-usage/subscription-usage-page.tsx": { p1: 1, p2: 0, p3: 0 },
};

describe("ui-locale guard: no new language-blind date or number formatting", () => {
  const actual = scan();

  if (process.env.PRINT_UI_LOCALE_BASELINE) {
    const printable = Object.fromEntries(
      [...actual.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([path, hits]) => [path, countsOf(hits)]),
    );
    console.error(JSON.stringify(printable, null, 2));
  }

  it("adds no language-blind formatting beyond the baseline", () => {
    const offenders: string[] = [];
    for (const [path, hits] of actual) {
      const counts = countsOf(hits);
      const allowed = BASELINE[path] ?? { p1: 0, p2: 0, p3: 0 };
      for (const pattern of ["p1", "p2", "p3"] as const) {
        if (counts[pattern] > allowed[pattern]) {
          offenders.push(
            ...hits
              .filter((h) => h.pattern === pattern)
              .map((h) => `${path}:${h.line}: ${h.text} (${pattern}: ${counts[pattern]} > baseline ${allowed[pattern]})`),
          );
        }
      }
    }
    expect(
      offenders,
      "Format dates and numbers with formatUiDate / formatUiNumber / relativeTimeFromNow from @/lib/ui-locale, " +
        "or, for a reviewed machine format, raise the file's entry in BASELINE with a `// machine format:` comment.",
    ).toEqual([]);
  });

  it("has no stale baseline entries", () => {
    const stale: string[] = [];
    for (const [path, allowed] of Object.entries(BASELINE)) {
      const counts = countsOf(actual.get(path) ?? []);
      for (const pattern of ["p1", "p2", "p3"] as const) {
        if (counts[pattern] < allowed[pattern]) {
          stale.push(`${path}: ${pattern} is ${counts[pattern]}, baseline ${allowed[pattern]}`);
        }
      }
    }
    expect(stale, "stale baseline: lower these entries in BASELINE to the current counts").toEqual([]);
  });

  it("detects each pattern (self-check)", () => {
    const hits = countsOf(
      scanFile(
        [
          'import { format, formatDistanceToNow } from "date-fns";',
          "const a = value.toLocaleString();",
          'const b = d.toLocaleDateString("en-US", {});',
          "const c = d.toLocaleTimeString(undefined, {});",
          "const e = n.toLocaleString([]);",
          "const f = new Intl.NumberFormat();",
          'const g = new Intl.DateTimeFormat("en-GB", {});',
          'const h = format(d, "d MMM");',
          "const i = formatDistanceToNow(d);",
          "const j = new Intl.DateTimeFormat(locale).format(d);",
          "const k = d.toLocaleString(locale);",
          "// const l = value.toLocaleString();",
        ].join("\n"),
      ),
    );
    expect(hits).toEqual({ p1: 4, p2: 2, p3: 2 });
  });
});
