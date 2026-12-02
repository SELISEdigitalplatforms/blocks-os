import { useState } from "react";
import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { GitCommitHorizontal, Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { showErrorToast, showInfoToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeList } from "@/modules/logic/function-app/components/change-list/change-list";
import { WorkspaceDiff } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useCommitChanges, useDiscardFiles, useWorkspace, useWorkspaceDiff } from "@/modules/logic/function-app/hooks/use-workspace";
import { changedFiles, languageOf } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

const MAX_MESSAGE = 500;

/** "Commit changes": a named snapshot of the whole working copy. A merge conflict opens the merge view. */
export const CommitDialog = ({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { data: workspace, refetch } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const { data: diff } = useWorkspaceDiff(null, null, { enabled: open });
  const commit = useCommitChanges();
  const discardFiles = useDiscardFiles();
  const [message, setMessage] = useState("");
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [active, setActive] = useState<string | null>(null);
  const [sideBySide, setSideBySide] = useState(false);
  const files = changedFiles(workspace);
  const shown = active ?? files[0]?.path ?? null;
  const entry = diff?.find((item) => item.path === shown);
  const allSelected = files.length > 0 && files.every((file) => selected.has(file.path));
  const hasOpenConflicts = (workspace?.conflicts.length ?? 0) > 0;

  const close = (next: boolean) => {
    if (!next) {
      setSelected(new Set());
      setActive(null);
    }
    onOpenChange(next);
  };

  const submit = async () => {
    if (!workspace || !message.trim()) return;
    try {
      const result = await commit.mutateAsync({ message: message.trim(), expectedVersion: workspace.version });
      showSuccessToast({ description: t("COMMIT.DONE", { id: shortId(result.commit?.id) }) });
      setMessage("");
      close(false);
    } catch (error) {
      const info = errorInfo(error);
      if (info.conflicts?.length || info.code === "FN_MERGE_CONFLICT") {
        showInfoToast({ description: t("COMMIT.CONFLICTS") });
        close(false);
        navigate(scoped(FUNCTION_APP_ROUTES.MERGE));
        return;
      }
      if (isStaleVersion(error)) {
        await refetch();
        showInfoToast({ description: t("COMMIT.STALE") });
        return;
      }
      showErrorToast({ errors: info.message ?? t("COMMIT.FAILED") });
    }
  };

  const discardSelected = async () => {
    if (!workspace || selected.size === 0) return;
    try {
      await discardFiles.mutateAsync({ copy: workspace, paths: [...selected] });
      setSelected(new Set());
      setActive(null);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DISCARD.FAILED") });
    }
  };

  const toggle = (path: string, checked: boolean) =>
    setSelected((current) => {
      const next = new Set(current);
      if (checked) next.add(path);
      else next.delete(path);
      return next;
    });

  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="max-w-4xl">
        <DialogHeader className="flex-row items-center gap-4">
          <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-primary/10 text-primary">
            <GitCommitHorizontal className="h-5 w-5" />
          </span>
          <div className="min-w-0 flex-1 space-y-0.5">
            <DialogTitle className="tracking-tight">{t("COMMIT.TITLE")}</DialogTitle>
            <DialogDescription>
              {withCode(t("COMMIT.DESCRIPTION", { base: shortId(workspace?.baseCommitId) || "—" }))}
            </DialogDescription>
          </div>
        </DialogHeader>

        {files.length === 0 ? (
          <p className="py-8 text-center text-sm text-medium-emphasis">{t("COMMIT.NOTHING")}</p>
        ) : (
          <div className="grid gap-4 md:grid-cols-[minmax(0,320px)_minmax(0,1fr)]">
            <div className="flex min-w-0 flex-col gap-3">
              <div className="flex items-center justify-between text-xs">
                <span className="font-semibold">{t("COMMIT.CHANGES", { count: files.length })}</span>
                <label className="flex items-center gap-1.5 text-medium-emphasis">
                  <Checkbox
                    checked={allSelected}
                    onCheckedChange={(checked) => setSelected(checked === true ? new Set(files.map((file) => file.path)) : new Set())}
                  />
                  <span>{t("COMMIT.SELECT_ALL")}</span>
                </label>
              </div>
              <ChangeList
                files={files}
                conflicts={workspace?.conflicts ?? []}
                diff={diff}
                selected={selected}
                onToggle={toggle}
                active={shown}
                onOpen={setActive}
              />
              {hasOpenConflicts && <p className="text-xs text-error">{t("COMMIT.OPEN_CONFLICTS")}</p>}
              {workspace?.behind && <p className="text-xs text-warning-800">{t("COMMIT.BEHIND")}</p>}
              <div className="space-y-1.5">
                <Label htmlFor="fa-commit-message">{t("COMMIT.MESSAGE")}</Label>
                <Input
                  id="fa-commit-message"
                  maxLength={MAX_MESSAGE}
                  placeholder={t("COMMIT.MESSAGE_PLACEHOLDER")}
                  value={message}
                  onChange={(event) => setMessage(event.target.value)}
                />
              </div>
            </div>
            <div className="flex min-w-0 flex-col overflow-hidden rounded-md border">
              <div className="flex items-center justify-between gap-2 border-b bg-surface-app pr-3">
                <span className="truncate border-b-2 border-primary px-4 py-2.5 font-mono text-xs font-semibold text-primary">{shown}</span>
                <div className="inline-flex h-7 items-center rounded-md bg-muted p-0.5 text-xs">
                  {[false, true].map((value) => (
                    <button
                      key={String(value)}
                      type="button"
                      className={cn("h-6 rounded-sm px-2.5 text-muted-foreground", sideBySide === value && "bg-background text-foreground shadow-sm")}
                      onClick={() => setSideBySide(value)}
                    >
                      {value ? t("COMMIT.SIDE_BY_SIDE") : t("COMMIT.INLINE")}
                    </button>
                  ))}
                </div>
              </div>
              <div className="h-[340px]">
                {shown && (
                  <WorkspaceDiff
                    original={entry?.oldContent ?? ""}
                    modified={entry?.newContent ?? ""}
                    language={languageOf(shown)}
                    sideBySide={sideBySide}
                  />
                )}
              </div>
            </div>
          </div>
        )}

        <DialogFooter className="flex-wrap items-center gap-2 sm:justify-between">
          <p className="text-xs text-medium-emphasis">
            {settings?.deployedCommitId
              ? withCode(t("COMMIT.LIVE_STAYS", { commit: shortId(settings.deployedCommitId) }))
              : t("COMMIT.NOT_DEPLOYED")}
          </p>
          <div className="flex gap-2">
            <Button variant="outline" onClick={() => discardSelected()} disabled={selected.size === 0 || discardFiles.isPending}>
              {t("COMMIT.DISCARD_SELECTED")}
            </Button>
            <Button variant="outline" onClick={() => close(false)}>
              {t("common:CANCEL")}
            </Button>
            <Button
              className="gap-1.5"
              onClick={() => submit()}
              disabled={!message.trim() || files.length === 0 || commit.isPending}
            >
              {commit.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
              {t("COMMIT.CONFIRM", { count: files.length })}
            </Button>
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
