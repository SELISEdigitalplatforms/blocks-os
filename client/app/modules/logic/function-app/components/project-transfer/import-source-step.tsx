import { useRef, useState, type DragEvent } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, Loader2, Upload, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import {
  MAX_ZIP_BYTES,
  versionLabel,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import type { IImportPreview } from "@/modules/logic/function-app/components/project-transfer/transfer.types";
import {
  useImportProjects,
  usePreviewProject,
  usePreviewZip,
  useProjectVersions,
} from "@/modules/logic/function-app/components/project-transfer/use-transfer";

type Mode = "zip" | "project";

const LIVE = "live";

const ModeCard = ({
  active,
  title,
  hint,
  onClick,
}: Readonly<{ active: boolean; title: string; hint: string; onClick: () => void }>) => (
  <button
    type="button"
    aria-pressed={active}
    onClick={onClick}
    className={cn(
      "flex flex-col gap-1 rounded-lg border p-3.5 text-left",
      active ? "border-primary bg-primary/5" : "border-border hover:bg-muted/50",
    )}
  >
    <span className="text-sm font-semibold">{title}</span>
    <span className="text-xs text-medium-emphasis">{hint}</span>
  </button>
);

/** Upload: a drop zone and a file picker; a zip over 20 MB is refused before it is sent. */
const ZipPicker = ({
  file,
  onFile,
}: Readonly<{ file: File | null; onFile: (file: File | null, error: string | null) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const input = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);

  const take = (picked: File | undefined) => {
    if (!picked) return;
    onFile(
      picked.size > MAX_ZIP_BYTES ? null : picked,
      picked.size > MAX_ZIP_BYTES ? t("TRANSFER.TOO_LARGE") : null,
    );
  };

  const drop = (event: DragEvent<HTMLLabelElement>) => {
    event.preventDefault();
    setDragging(false);
    take(event.dataTransfer.files[0]);
  };

  return (
    <label
      htmlFor="import-zip-input"
      onDragOver={(event) => {
        event.preventDefault();
        setDragging(true);
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={drop}
      className={cn(
        "flex cursor-pointer flex-col items-center gap-2 rounded-lg border-2 border-dashed p-6 text-center",
        dragging ? "border-primary bg-primary/10" : "border-primary/40 bg-primary/5",
      )}
    >
      <Upload className="h-7 w-7 text-primary" aria-hidden="true" />
      <span className="text-sm">
        <strong>{t("TRANSFER.DROP_HERE")}</strong>{" "}
        <span className="text-primary underline">{t("TRANSFER.CHOOSE_FILE")}</span>
      </span>
      <span className="text-xs text-medium-emphasis">
        {file ? file.name : t("TRANSFER.ZIP_LIMIT")}
      </span>
      <input
        id="import-zip-input"
        ref={input}
        type="file"
        accept=".zip,application/zip"
        className="sr-only"
        onChange={(event) => {
          take(event.target.files?.[0]);
          if (input.current) input.current.value = "";
        }}
      />
    </label>
  );
};

/** From another project: the projects the user can open, then Live or a saved version. */
const ProjectPicker = ({
  projectId,
  version,
  onChange,
}: Readonly<{
  projectId: string | null;
  version: string;
  onChange: (projectId: string | null, version: string) => void;
}>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const projects = useImportProjects(true);
  const versions = useProjectVersions(projectId);

  if (projects.isPending)
    return <p className="text-sm text-medium-emphasis">{t("TRANSFER.LOADING")}</p>;
  if (projects.isError)
    return (
      <p className="text-sm text-error">
        {scmErrorMessage(projects.error, t("TRANSFER.PROJECTS_FAILED"))}
      </p>
    );
  if (projects.data.length === 0)
    return <p className="text-sm text-medium-emphasis">{t("TRANSFER.NO_PROJECTS")}</p>;

  const versionOptions = versions.data?.versions ?? [];
  return (
    <div className="grid gap-3 sm:grid-cols-2">
      <Select value={projectId ?? undefined} onValueChange={(value) => onChange(value, LIVE)}>
        <SelectTrigger aria-label={t("TRANSFER.PROJECT")}>
          <SelectValue placeholder={t("TRANSFER.PICK_PROJECT")} />
        </SelectTrigger>
        <SelectContent>
          {projects.data.map((project) => (
            <SelectItem key={project.projectId} value={project.projectId}>
              {project.environment ? `${project.name} · ${project.environment}` : project.name}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      <Select
        value={version}
        onValueChange={(value) => onChange(projectId, value)}
        disabled={!projectId || versions.isPending}
      >
        <SelectTrigger aria-label={t("TRANSFER.VERSION")}>
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {versions.data?.live && (
            <SelectItem value={LIVE}>
              {t("TRANSFER.LIVE_VERSION", { number: versions.data.live.number })}
            </SelectItem>
          )}
          {!versions.data?.live && <SelectItem value={LIVE}>{t("TRANSFER.LIVE")}</SelectItem>}
          {versionOptions.map((item) => (
            <SelectItem
              key={item.commitId}
              value={item.commitId}
              className="max-w-[min(28rem,90vw)] truncate"
            >
              {versionLabel(item.number, item.message)}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      {versions.isError && (
        <p className="text-sm text-error sm:col-span-2">
          {scmErrorMessage(versions.error, t("TRANSFER.PROJECTS_FAILED"))}
        </p>
      )}
    </div>
  );
};

/** Import step 1: upload an export zip or pick another project; the server checks the source and answers the review. */
export const ImportSourceStep = ({
  onReview,
  onCancel,
}: Readonly<{ onReview: (preview: IImportPreview) => void; onCancel: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [mode, setMode] = useState<Mode>("zip");
  const [file, setFile] = useState<File | null>(null);
  const [localError, setLocalError] = useState<string | null>(null);
  const [projectId, setProjectId] = useState<string | null>(null);
  const [version, setVersion] = useState(LIVE);
  const zip = usePreviewZip();
  const project = usePreviewProject();
  const running = zip.isPending || project.isPending;
  const failure = mode === "zip" ? zip.error : project.error;
  const canReview = mode === "zip" ? !!file : !!projectId;

  const review = () => {
    if (mode === "zip" && file) zip.mutate(file, { onSuccess: onReview });
    if (mode === "project" && projectId)
      project.mutate({ projectId, version }, { onSuccess: onReview });
  };

  const refusal =
    localError ?? (failure ? scmErrorMessage(failure, t("TRANSFER.REVIEW_FAILED")) : null);

  return (
    <div className="flex flex-col gap-4">
      <div className="grid gap-3 sm:grid-cols-2">
        <ModeCard
          active={mode === "zip"}
          title={t("TRANSFER.UPLOAD_ZIP")}
          hint={t("TRANSFER.UPLOAD_ZIP_HINT")}
          onClick={() => setMode("zip")}
        />
        <ModeCard
          active={mode === "project"}
          title={t("TRANSFER.FROM_PROJECT")}
          hint={t("TRANSFER.FROM_PROJECT_HINT")}
          onClick={() => setMode("project")}
        />
      </div>
      {mode === "zip" ? (
        <ZipPicker
          file={file}
          onFile={(picked, error) => {
            setFile(picked);
            setLocalError(error);
            zip.reset();
          }}
        />
      ) : (
        <ProjectPicker
          projectId={projectId}
          version={version}
          onChange={(nextProject, nextVersion) => {
            setProjectId(nextProject);
            setVersion(nextVersion);
            project.reset();
          }}
        />
      )}
      {refusal && (
        <p
          role="alert"
          className="flex items-start gap-2 rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700"
        >
          <XCircle className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />
          <span>{refusal}</span>
        </p>
      )}
      {mode === "zip" && file && !refusal && (
        <p className="flex items-center gap-2 text-sm text-medium-emphasis">
          <CheckCircle2 className="h-4 w-4 text-success" aria-hidden="true" />
          <span className="font-mono">{file.name}</span>
        </p>
      )}
      <div className="flex flex-col gap-1 rounded-md bg-muted px-3.5 py-3 text-xs text-medium-emphasis">
        <span className="font-semibold text-high-emphasis">{t("TRANSFER.BEFORE_TITLE")}</span>
        <span>{t("TRANSFER.BEFORE_1")}</span>
        <span>{t("TRANSFER.BEFORE_2")}</span>
        <span>{t("TRANSFER.BEFORE_3")}</span>
      </div>
      <div className="flex justify-end gap-2 border-t pt-4">
        <Button variant="outline" onClick={onCancel}>
          {t("TRANSFER.CANCEL")}
        </Button>
        <Button className="gap-2" disabled={!canReview || running || !!localError} onClick={review}>
          {running && <Loader2 className="h-4 w-4 animate-spin" />}
          <span>{t("TRANSFER.REVIEW_CHANGES")}</span>
        </Button>
      </div>
    </div>
  );
};
