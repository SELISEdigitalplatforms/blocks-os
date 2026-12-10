/** Which version an export reads: the draft, the live version or a saved version (its commit id). */
export type ExportVersion = "draft" | "live" | string;

/** What the export dialog shows before the download (server: `ExportSummary`). */
export interface IExportSummary {
  fileName: string;
  source: "draft" | "live" | "version";
  commitId: string | null;
  version: number | null;
  fileCount: number;
  /** Size before compression. */
  totalBytes: number;
}

export interface ITransferProject {
  projectId: string;
  name: string;
  environment: string | null;
}

export interface ITransferVersion {
  commitId: string;
  number: number;
  message: string;
  authorEmail: string | null;
  createdAt: string;
}

export interface ITransferVersions {
  live: ITransferVersion | null;
  versions: ITransferVersion[];
}

export type ImportFileStatus = "new" | "changed" | "onlyHere";
export type ImportResolution = "mine" | "incoming" | "both";
export type ImportPackageKind = "add" | "update" | "older";

export interface IImportSource {
  kind: "zip" | "project";
  label: string;
  projectName: string | null;
  version: string | null;
  fileName: string | null;
  fileCount: number;
}

export interface IImportFile {
  path: string;
  status: ImportFileStatus;
  /** Changed in the draft (against its base) and by the import. */
  conflict: boolean;
  additions: number;
  deletions: number;
}

export interface IImportPackage {
  name: string;
  kind: ImportPackageKind;
  here: string | null;
  incoming: string;
}

/** Access labels: `public`, `signed-in`, `rules` or `permission:<name>`. */
export interface IImportSettings {
  functionId: string;
  isNew: boolean;
  changes: string[];
  accessBefore: string | null;
  accessAfter: string | null;
  accessLooser: boolean;
  newPermission: string | null;
}

export interface IImportName {
  name: string;
  kind: "config" | "secret";
  missing: boolean;
}

export interface IImportPreview {
  previewId: string;
  expiresAt: string;
  source: IImportSource;
  projectName: string;
  draftBaseCommitId: string | null;
  draftVersion: number;
  files: IImportFile[];
  packages: IImportPackage[];
  settings: IImportSettings[];
  names: IImportName[];
}

export interface IImportFileContent {
  path: string;
  mine: string | null;
  incoming: string | null;
  base: string | null;
}

export interface IImportFileChoice {
  path: string;
  include: boolean;
  resolution?: ImportResolution;
}

export interface IImportApplyRequest {
  files: IImportFileChoice[];
  packages: { name: string; take: boolean }[];
  removeOnlyHere: boolean;
}

export interface IImportApplyResult {
  version: number;
  added: number;
  changed: number;
  removed: number;
  conflictsResolved: number;
  /** Files written with conflict markers ("Edit both"). */
  toEdit: string[];
  packages: string[];
  findings: number;
}

/** The user's choices in the review (client state). */
export interface IReviewChoices {
  /** Files turned off (new / changed), or only-here files kept when "remove" is on. */
  excluded: ReadonlySet<string>;
  resolutions: Readonly<Record<string, ImportResolution>>;
  /** Package name → take the incoming version. Missing = the default (add/update yes, older no). */
  packages: Readonly<Record<string, boolean>>;
  removeOnlyHere: boolean;
  viewed: ReadonlySet<string>;
}
