import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { refreshWorkspace, WORKSPACE_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-workspace";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";

/**
 * Edits one settings file (`.blocks/functions/<id>.json` or `.blocks/middleware/<name>.json`) as an object. The
 * draft is compared by its written text, so a change and its undo is not a change. Saving reads the working copy
 * version at that moment, so it can follow a code save in the same click.
 */
export const useSettingsDraft = <T extends object>(
  path: string,
  savedText: string | undefined,
  parse: (text: string | undefined) => T,
  serialize: (value: T) => string,
) => {
  const queryClient = useQueryClient();
  const [draft, setDraft] = useState<{ path: string; value: T } | null>(null);
  const [isSaving, setIsSaving] = useState(false);
  const saved = parse(savedText);
  const value = draft?.path === path ? draft.value : saved;
  const text = serialize(value);
  const isDirty = draft?.path === path && text !== serialize(saved);

  const patch = (change: Partial<T>) =>
    setDraft((current) => ({ path, value: { ...(current?.path === path ? current.value : saved), ...change } }));
  const replace = (next: T) => setDraft({ path, value: next });
  const reset = () => setDraft(null);

  /** Writes the draft; the caller handles a refused save (stale version, bad shape). */
  const save = async () => {
    if (!isDirty) return true;
    const version = queryClient.getQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY)?.version;
    if (version === undefined) return false;
    setIsSaving(true);
    try {
      const result = await functionAppService.saveFile(path, text, version);
      queryClient.setQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY, (copy) => (copy ? { ...copy, version: result.version } : copy));
      await refreshWorkspace(queryClient);
      // Clears the draft only when nothing changed while saving (typing on during a save keeps the newer text).
      setDraft((current) => (current?.path === path && serialize(current.value) === text ? null : current));
      return true;
    } catch (error) {
      await refreshWorkspace(queryClient);
      throw error;
    } finally {
      setIsSaving(false);
    }
  };

  return { value, isDirty, isSaving, patch, replace, reset, save };
};
