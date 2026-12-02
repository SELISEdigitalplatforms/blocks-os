import { useState } from "react";
import { FilePlus2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { showErrorToast } from "@/hooks/use-toast";
import {
  FUNCTION_APP_MODULE,
  LIB_NAME_PATTERN,
  MIDDLEWARE_NAME_PATTERN,
  WORKSPACE_PATHS,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { INIT_TEMPLATE, LIB_TEMPLATE, middlewareTemplate } from "@/modules/logic/function-app/constants/templates";
import { ChoiceCards } from "@/modules/logic/function-app/components/choice-cards/choice-cards";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { useSaveFiles, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { MIDDLEWARE_PHASES, type MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { middlewareFile, middlewareSettingsFile, presentFiles } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

const TS_EXTENSION = ".ts";

export type NewFileKind = "middleware" | "lib" | "init";

const KINDS: { kind: NewFileKind; titleKey: string; hintKey: string }[] = [
  { kind: "middleware", titleKey: "NEW_FILE.MIDDLEWARE", hintKey: "NEW_FILE.MIDDLEWARE_HINT" },
  { kind: "lib", titleKey: "NEW_FILE.LIB", hintKey: "NEW_FILE.LIB_HINT" },
  { kind: "init", titleKey: "NEW_FILE.INIT", hintKey: "NEW_FILE.INIT_HINT" },
];

export const PHASE_KEYS: Record<MiddlewarePhase, string> = {
  before: "PHASES.BEFORE",
  after: "PHASES.AFTER",
  error: "PHASES.ERROR",
};

/** The path a new file gets. */
export const newFilePath = (kind: NewFileKind, name: string) => {
  if (kind === "init") return WORKSPACE_PATHS.INIT;
  if (kind === "lib") return `${WORKSPACE_PATHS.LIB}${name}.ts`;
  return middlewareFile(name);
};

/** Why the name cannot be used, as an i18n key, or null. */
export const newFileProblem = (kind: NewFileKind, name: string, copy: IWorkingCopy | undefined): string | null => {
  const paths = new Set(presentFiles(copy).map((file) => file.path));
  if (kind === "init") return paths.has(WORKSPACE_PATHS.INIT) ? "NEW_FILE.INIT_EXISTS" : null;
  const pattern = kind === "lib" ? LIB_NAME_PATTERN : MIDDLEWARE_NAME_PATTERN;
  if (!pattern.test(name)) return "NEW_FILE.NAME_RULE";
  return paths.has(newFilePath(kind, name)) ? "NEW_FILE.NAME_TAKEN" : null;
};

/** Middleware is added after the last one, so a new rule does not jump ahead of the existing chain. */
const nextOrder = (snapshotOrders: number[]) => (snapshotOrders.length ? Math.max(...snapshotOrders) + 1 : 1);

interface INewFileDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onCreated: (path: string) => void;
  /** Orders of the existing middleware (from their settings files). */
  middlewareOrders?: number[];
  initialKind?: NewFileKind;
}

/** "New file": middleware (with its settings file), a lib file, or the one init.ts. */
export const NewFileDialog = ({ open, onOpenChange, onCreated, middlewareOrders = [], initialKind = "middleware" }: INewFileDialogProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const saveFiles = useSaveFiles();
  const [kind, setKind] = useState<NewFileKind>(initialKind);
  const [name, setName] = useState("");
  const [phases, setPhases] = useState<MiddlewarePhase[]>(["before"]);
  const [touched, setTouched] = useState(false);

  const trimmed = name.trim();
  const problemKey = newFileProblem(kind, trimmed, workspace) ?? (kind === "middleware" && phases.length === 0 ? "NEW_FILE.PICK_PHASE" : null);
  const path = newFilePath(kind, trimmed || "<name>");
  const hasInit = presentFiles(workspace).some((file) => file.path === WORKSPACE_PATHS.INIT);

  const close = (next: boolean) => {
    if (!next) {
      setName("");
      setPhases(["before"]);
      setTouched(false);
      setKind(initialKind);
    }
    onOpenChange(next);
  };

  const filesToSave = () => {
    if (kind === "init") return [{ path: WORKSPACE_PATHS.INIT, content: INIT_TEMPLATE }];
    if (kind === "lib") return [{ path: newFilePath("lib", trimmed), content: LIB_TEMPLATE }];
    return [
      { path: middlewareFile(trimmed), content: middlewareTemplate(trimmed, phases) },
      {
        path: middlewareSettingsFile(trimmed),
        content: serializeSettings({ order: nextOrder(middlewareOrders), phases }),
      },
    ];
  };

  const create = async () => {
    setTouched(true);
    if (problemKey || !workspace) return;
    try {
      await saveFiles.mutateAsync({ expectedVersion: workspace.version, files: filesToSave() });
      const created = newFilePath(kind, trimmed);
      close(false);
      onCreated(created);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("NEW_FILE.FAILED") });
    }
  };

  const togglePhase = (phase: MiddlewarePhase, checked: boolean) =>
    setPhases((current) => (checked ? MIDDLEWARE_PHASES.filter((p) => p === phase || current.includes(p)) : current.filter((p) => p !== phase)));

  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="max-w-lg">
        <DialogHeader className="flex-row items-center gap-4">
          <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-primary/10 text-primary">
            <FilePlus2 className="h-5 w-5" />
          </span>
          <div className="min-w-0 flex-1 space-y-0.5">
            <DialogTitle className="tracking-tight">{t("NEW_FILE.TITLE")}</DialogTitle>
            <DialogDescription>{t("NEW_FILE.DESCRIPTION")}</DialogDescription>
          </div>
        </DialogHeader>

        <div className="space-y-5">
          <div className="space-y-2">
            <Label>{t("NEW_FILE.TYPE")}</Label>
            <ChoiceCards
              name="fa-file-kind"
              label={t("NEW_FILE.TYPE")}
              value={kind}
              onChange={setKind}
              choices={KINDS.map((item) => ({
                value: item.kind,
                title: t(item.titleKey),
                description: withCode(t(item.hintKey)),
                disabled: item.kind === "init" && hasInit,
              }))}
            />
          </div>

          {kind !== "init" && (
            <div className="space-y-2">
              <Label htmlFor="fa-new-file-name">{t("NEW_FILE.NAME")}</Label>
              <div className="flex items-center rounded-md border border-input bg-background pl-3 text-sm">
                <span className="font-mono text-medium-emphasis">{kind === "lib" ? WORKSPACE_PATHS.LIB : WORKSPACE_PATHS.MIDDLEWARE}</span>
                <Input
                  id="fa-new-file-name"
                  className="border-0 px-1 font-mono shadow-none focus-visible:ring-0"
                  placeholder={kind === "lib" ? "pricing" : "check-plan"}
                  value={name}
                  onChange={(event) => setName(event.target.value)}
                  onBlur={() => setTouched(true)}
                />
                <span className="pr-3 font-mono text-medium-emphasis">{TS_EXTENSION}</span>
              </div>
              <p className="text-xs text-medium-emphasis">{t("NEW_FILE.NAME_HINT")}</p>
            </div>
          )}

          {kind === "middleware" && (
            <div className="space-y-2">
              <Label>{t("NEW_FILE.PHASES")}</Label>
              <div className="flex flex-wrap gap-4">
                {MIDDLEWARE_PHASES.map((phase) => (
                  <label key={phase} className="flex items-center gap-2 text-sm">
                    <Checkbox checked={phases.includes(phase)} onCheckedChange={(checked) => togglePhase(phase, checked === true)} />
                    <span>{t(PHASE_KEYS[phase])}</span>
                  </label>
                ))}
              </div>
              <p className="text-xs text-medium-emphasis">{t("NEW_FILE.RULES_LATER")}</p>
            </div>
          )}

          {touched && problemKey && <p className="text-xs text-error">{t(problemKey)}</p>}

          <p className="flex flex-wrap items-center gap-1.5 text-xs text-medium-emphasis">
            {withCode(t("NEW_FILE.CREATES", { path }))}
            <ChangeMark mark="A" />
            <span>{t("NEW_FUNCTION.UNTIL_COMMIT")}</span>
          </p>

          <div className="flex items-center justify-end gap-2 pt-2">
            <Button type="button" variant="outline" onClick={() => close(false)} disabled={saveFiles.isPending}>
              {t("common:CANCEL")}
            </Button>
            <Button type="button" onClick={() => create()} disabled={saveFiles.isPending || !workspace} className="min-w-28">
              {saveFiles.isPending ? t("NEW_FUNCTION.CREATING") : t("NEW_FILE.CREATE")}
            </Button>
          </div>
        </div>
      </DialogContent>
    </Dialog>
  );
};
