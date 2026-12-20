/** VS Code's file icon in text form: "TS" for TypeScript, "{}" for JSON. */
export const FileIcon = ({ path }: Readonly<{ path: string }>) => (
  <span className="wb-file-icon" aria-hidden="true">
    {path.endsWith(".json") ? "{}" : "TS"}
  </span>
);
