import type {
  IImportApplyRequest,
  IImportApplyResult,
  IImportFile,
  IImportPackage,
  IImportPreview,
  IReviewChoices,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

export const MAX_ZIP_BYTES = 20 * 1024 * 1024;
export const PERMISSION_PREFIX = "permission:";

/** "v11 · Fix VAT" (the message only when there is one). */
export const versionLabel = (
  number: number | string | undefined,
  message: string | null | undefined,
) => [`v${number ?? ""}`, message].filter(Boolean).join(" · ");

export const emptyChoices = (): IReviewChoices => ({
  excluded: new Set(),
  resolutions: {},
  packages: {},
  removeOnlyHere: false,
  viewed: new Set(),
});

/** "~48 KB" / "~1.2 MB" (the size before compression, so always "about"). */
export const formatSize = (bytes: number) => {
  if (bytes < 1024) return `~${bytes} B`;
  if (bytes < 1024 * 1024) return `~${Math.max(1, Math.round(bytes / 1024))} KB`;
  return `~${(bytes / (1024 * 1024)).toFixed(1)} MB`;
};

/** Take the incoming version of a package: the user's pick, else yes for new and newer, no for older. */
export const takesPackage = (pkg: IImportPackage, choices: IReviewChoices) =>
  choices.packages[pkg.name] ?? pkg.kind !== "older";

/** True when the file's incoming side lands in the draft (only-here files: true when they are removed). */
export const isIncluded = (file: IImportFile, choices: IReviewChoices) => {
  if (file.status === "onlyHere") return choices.removeOnlyHere && !choices.excluded.has(file.path);
  if (file.conflict)
    return (
      choices.resolutions[file.path] !== undefined && choices.resolutions[file.path] !== "mine"
    );
  return !choices.excluded.has(file.path);
};

/** Conflicts without a resolution: the import stays disabled until this is empty. */
export const unresolvedConflicts = (preview: IImportPreview, choices: IReviewChoices) =>
  preview.files.filter((file) => file.conflict && choices.resolutions[file.path] === undefined);

/** The files the review lists in "Files changed" (all of them: new, changed, conflicts and only here). */
export const reviewCounts = (files: readonly IImportFile[]) => ({
  total: files.length,
  additions: files.reduce((sum, file) => sum + file.additions, 0),
  deletions: files.reduce((sum, file) => sum + file.deletions, 0),
  added: files.filter((file) => file.status === "new" && !file.conflict).length,
  changed: files.filter((file) => file.status === "changed" && !file.conflict).length,
  onlyHere: files.filter((file) => file.status === "onlyHere").length,
  conflicts: files.filter((file) => file.conflict).length,
});

/** Settings entries that need a look: access became looser (e.g. Signed-in → Public). */
export const accessChecks = (preview: IImportPreview) =>
  preview.settings.filter((entry) => entry.accessLooser);

export const missingNames = (preview: IImportPreview) =>
  preview.names.filter((name) => name.missing);

export const buildApplyRequest = (
  preview: IImportPreview,
  choices: IReviewChoices,
): IImportApplyRequest => ({
  files: preview.files.map((file) => ({
    path: file.path,
    include: !choices.excluded.has(file.path),
    ...(file.conflict && choices.resolutions[file.path]
      ? { resolution: choices.resolutions[file.path] }
      : {}),
  })),
  packages: preview.packages.map((pkg) => ({ name: pkg.name, take: takesPackage(pkg, choices) })),
  removeOnlyHere: choices.removeOnlyHere,
});

/** A row of the review's file tree: a folder heading or a file, with its depth. */
export interface ITreeRow {
  key: string;
  depth: number;
  name: string;
  file: IImportFile | null;
}

/** Folders and files in path order; `filter` keeps files whose path contains it (case-insensitive) and their folders. */
export const fileTree = (files: readonly IImportFile[], filter: string): ITreeRow[] => {
  const needle = filter.trim().toLowerCase();
  const kept = [...files]
    .filter((file) => !needle || file.path.toLowerCase().includes(needle))
    .sort((a, b) => a.path.localeCompare(b.path));
  const rows: ITreeRow[] = [];
  const opened = new Set<string>();
  for (const file of kept) {
    const parts = file.path.split("/");
    parts.slice(0, -1).forEach((name, depth) => {
      const folder = parts.slice(0, depth + 1).join("/");
      if (opened.has(folder)) return;
      opened.add(folder);
      rows.push({ key: `${folder}/`, depth, name, file: null });
    });
    rows.push({ key: file.path, depth: parts.length - 1, name: parts.at(-1) ?? file.path, file });
  }
  return rows;
};

/** One to-do before deploy on the done screen. */
export type TodoItem =
  | { kind: "config"; name: string }
  | { kind: "secret"; name: string }
  | { kind: "permission"; name: string; functionId: string }
  | { kind: "access"; functionId: string }
  | { kind: "edit"; path: string };

/** What is left before a deploy: files to fix ("Edit both"), missing names, roles for new permissions, access to check. */
export const todoItems = (preview: IImportPreview, result: IImportApplyResult): TodoItem[] => [
  ...result.toEdit.map((path): TodoItem => ({ kind: "edit", path })),
  ...missingNames(preview).map((name): TodoItem => ({ kind: name.kind, name: name.name })),
  ...preview.settings
    .filter((entry) => entry.newPermission)
    .map((entry): TodoItem => ({
      kind: "permission",
      name: entry.newPermission ?? "",
      functionId: entry.functionId,
    })),
  ...accessChecks(preview).map((entry): TodoItem => ({
    kind: "access",
    functionId: entry.functionId,
  })),
];

/** Packages kept as they are here (older incoming versions not taken, and turned-off ones). */
export const keptPackages = (preview: IImportPreview, result: IImportApplyResult) =>
  preview.packages
    .filter((pkg) => !result.packages.includes(pkg.name))
    .map((pkg) => (pkg.here ? `${pkg.name} ${pkg.here}` : pkg.name));
