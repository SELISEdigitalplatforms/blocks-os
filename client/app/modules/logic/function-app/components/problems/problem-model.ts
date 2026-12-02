import { PREVIEW_FOLDER } from "@/modules/logic/function-app/constants/guide-examples";
import type { IMissingImport } from "@/modules/logic/function-app/utils/code-scan";
import { parseErrorLocation } from "@/modules/logic/function-app/utils/code-scan";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";

/** One line of the PROBLEMS panel, whichever check found it. */

export type ProblemSeverity = "error" | "warning" | "info";
export type ProblemSource = "code" | "package" | "build";

export interface IProblem {
  id: string;
  severity: ProblemSeverity;
  message: string;
  source: ProblemSource;
  /** Workspace file, or null for a build finding that names no file. */
  path: string | null;
  line: number;
  column: number;
  /** Small code next to the message (TypeScript's `TS2322`, the build's code). */
  code?: string;
  /** For `package`: the name the quick fix adds. */
  packageName?: string;
}

/** The part of a Monaco marker the panel reads. */
export interface IMarkerLike {
  owner: string;
  resource: { path: string };
  severity: number;
  message: string;
  code?: string | { value: string };
  startLineNumber: number;
  startColumn: number;
}

/** Monaco's `MarkerSeverity` numbers. */
const SEVERITY_ERROR = 8;
const SEVERITY_WARNING = 4;
const SEVERITY_INFO = 2;

/** The marker owner of the "package not installed" markers (they are listed from the scan, not from Monaco). */
export const PACKAGE_MARKER_OWNER = "blocks-packages";

const severityOf = (marker: number): ProblemSeverity | null => {
  if (marker >= SEVERITY_ERROR) return "error";
  if (marker >= SEVERITY_WARNING) return "warning";
  return marker >= SEVERITY_INFO ? "info" : null;
};

const codeText = (code: IMarkerLike["code"]) => (typeof code === "object" ? code.value : code);

/** Problems from the editor's checks (TypeScript, JSON). Hints are left out; the package markers come from the scan. */
export const problemsFromMarkers = (markers: readonly IMarkerLike[]): IProblem[] =>
  markers.flatMap((marker) => {
    const severity = severityOf(marker.severity);
    if (!severity || marker.owner === PACKAGE_MARKER_OWNER) return [];
    const path = marker.resource.path.replace(/^\//, "");
    if (path.startsWith(`${PREVIEW_FOLDER}/`)) return [];
    const code = codeText(marker.code);
    return [
      {
        id: `code|${path}|${marker.startLineNumber}|${marker.startColumn}|${marker.message}`,
        severity,
        message: marker.message,
        source: "code" as const,
        path,
        line: marker.startLineNumber,
        column: marker.startColumn,
        code: code && /^\d+$/.test(code) ? `TS${code}` : code,
      },
    ];
  });

/** A warning per import of a package that package.json does not list. `message` is the translated sentence. */
export const problemsFromMissing = (missing: readonly IMissingImport[], message: (name: string) => string): IProblem[] =>
  missing.map((item) => ({
    id: `package|${item.path}|${item.line}|${item.name}`,
    severity: "warning",
    message: message(item.name),
    source: "package",
    path: item.path,
    line: item.line,
    column: item.startColumn,
    packageName: item.name,
  }));

/** Findings of the last build (deploy report). `where` may carry `file:line`. */
export const problemsFromBuild = (findings: readonly IBuildFinding[], severity: ProblemSeverity, paths: readonly string[]): IProblem[] =>
  findings.map((finding, index) => {
    const place = parseErrorLocation(finding.where, paths);
    return {
      id: `build|${severity}|${index}|${finding.code}|${finding.where}`,
      severity,
      message: finding.fix ? `${finding.message} ${finding.fix}` : finding.message,
      source: "build",
      path: place?.path ?? null,
      line: place?.line ?? 1,
      column: place?.column ?? 1,
      code: finding.code,
    };
  });

export interface IProblemCounts {
  errors: number;
  warnings: number;
}

export const countProblems = (problems: readonly IProblem[]): IProblemCounts => ({
  errors: problems.filter((problem) => problem.severity === "error").length,
  warnings: problems.filter((problem) => problem.severity === "warning").length,
});

const RANK: Readonly<Record<ProblemSeverity, number>> = { error: 0, warning: 1, info: 2 };

/** Errors first, then by file and line. */
export const sortProblems = (problems: readonly IProblem[]): IProblem[] =>
  [...problems].sort(
    (a, b) => RANK[a.severity] - RANK[b.severity] || (a.path ?? "").localeCompare(b.path ?? "") || a.line - b.line || a.column - b.column,
  );

/** Problems grouped by file, in the order of the sorted list. */
export const groupByFile = (problems: readonly IProblem[]): { path: string | null; items: IProblem[] }[] => {
  const groups = new Map<string | null, IProblem[]>();
  sortProblems(problems).forEach((problem) => groups.set(problem.path, [...(groups.get(problem.path) ?? []), problem]));
  return [...groups.entries()].map(([path, items]) => ({ path, items }));
};
