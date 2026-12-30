import { useCallback, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { refreshWorkspace, useSaveFile, useWorkspace, useWorkspaceFile } from "@/modules/logic/function-app/hooks/use-workspace";
import type { ICheckFinding } from "@/modules/logic/function-app/types/function-app.types";
import { isStaleVersion } from "@/modules/logic/function-app/utils/errors";

/** The newer text that stopped a save: what is in the working copy now. */
export interface ISaveConflict {
  theirs: string;
  /** The working copy version to send when the person keeps their own text. */
  version: number;
}

/**
 * One file being edited: the saved text, the person's draft, and saving with the working copy version. A save whose
 * version is stale (another tab or window changed the working copy) is stopped and turned into a conflict that holds
 * both texts — nothing is lost and nothing is overwritten without the person choosing.
 */
export const useFileDraft = (path: string | null) => {
  const queryClient = useQueryClient();
  const { data: workspace } = useWorkspace();
  const file = workspace?.files.find((item) => item.path === path && item.status !== "deleted");
  const saved = useWorkspaceFile(path, { hash: file?.hash, enabled: !!file });
  const save = useSaveFile();
  const [drafts, setDrafts] = useState<Record<string, string>>({});
  const [conflict, setConflict] = useState<ISaveConflict | null>(null);
  const [findings, setFindings] = useState<ICheckFinding[]>([]);

  const savedText = saved.data?.content ?? "";
  const draft = path && path in drafts ? drafts[path] : savedText;
  const isDirty = !!path && path in drafts && drafts[path] !== savedText;

  const setDraft = useCallback(
    (value: string) => {
      if (path) setDrafts((current) => ({ ...current, [path]: value }));
    },
    [path],
  );

  /** Drops the draft; with `saved`, only when the draft is still that text (keys typed during the save stay). */
  const forget = useCallback(
    (saved?: string) => {
      if (!path) return;
      setDrafts((current) => {
        if (!(path in current) || (saved !== undefined && current[path] !== saved)) return current;
        const next = { ...current };
        delete next[path];
        return next;
      });
    },
    [path],
  );

  const loadConflict = async () => {
    if (!path) return;
    const latest = await functionAppService.getWorkspace();
    const theirs = latest.files.some((item) => item.path === path && item.status !== "deleted")
      ? (await functionAppService.getFile(path)).content
      : "";
    setConflict({ theirs, version: latest.version });
  };

  /**
   * Saves the draft, or `content` when given (the formatted text, which the draft state has not caught up with yet).
   * Returns false when nothing was saved (stale version → conflict, or an error thrown).
   */
  const saveDraft = async (expectedVersion?: number, content?: string): Promise<boolean> => {
    if (!path || !workspace) return false;
    const text = content ?? draft;
    try {
      const result = await save.mutateAsync({ path, content: text, expectedVersion: expectedVersion ?? workspace.version });
      setFindings(result.findings ?? []);
      setConflict(null);
      forget(text);
      return true;
    } catch (error) {
      if (!isStaleVersion(error)) throw error;
      await loadConflict();
      return false;
    }
  };

  /** Drops the draft and shows the newer text. */
  const reloadTheirs = async () => {
    setConflict(null);
    forget();
    await refreshWorkspace(queryClient);
  };

  /** Saves the person's text over the newer one, now that they have seen both. */
  const keepMine = (text?: string) => {
    if (!conflict) return Promise.resolve(false);
    if (text !== undefined) setDraft(text);
    return saveWith(text ?? draft, conflict.version);
  };

  const saveWith = async (content: string, version: number) => {
    if (!path) return false;
    const result = await save.mutateAsync({ path, content, expectedVersion: version });
    setFindings(result.findings ?? []);
    setConflict(null);
    forget(content);
    return true;
  };

  return {
    exists: !!file,
    status: file?.status ?? null,
    isLoading: saved.isLoading,
    isError: saved.isError,
    savedText,
    draft,
    setDraft,
    isDirty,
    isSaving: save.isPending,
    saveDraft,
    conflict,
    reloadTheirs,
    keepMine,
    findings,
    discardDraft: () => forget(),
  };
};
