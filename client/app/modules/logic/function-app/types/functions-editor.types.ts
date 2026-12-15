/** Request and answer shapes of the editor endpoints: the batch of workspace changes. */

/** One change of a batch: `put` (path, content), `delete` (path) or `move` (path, to). */
export interface IWorkspaceChangeOp {
  op: "put" | "delete" | "move";
  path: string;
  content?: string;
  to?: string;
}

export interface IWorkspaceChangesResult {
  version: number;
  /** On-save findings of the put files: `where` may carry `file:line`. */
  findings: { code: string; where: string; message: string; fix: string }[];
}
