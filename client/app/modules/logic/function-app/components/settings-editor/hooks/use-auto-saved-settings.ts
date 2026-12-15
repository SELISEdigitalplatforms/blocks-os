import { useCallback, useEffect, useRef } from "react";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { registerDraftFlush, useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { useSettingsDraft } from "@/modules/logic/function-app/hooks/use-settings-draft";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";

/** Pause (ms) after the last change before the settings file is written. */
export const SETTINGS_SAVE_MS = 700;

/**
 * A settings file edited as an object and saved by itself a moment after the last change ("Saved as you change
 * them"), and at once when the tab closes or a deploy flushes drafts. A save stopped by a newer version elsewhere
 * drops this draft and shows the newer file: the other change is never overwritten.
 */
export const useAutoSavedSettings = <T extends object>(
  path: string,
  savedText: string | undefined,
  parse: (text: string | undefined) => T,
  serialize: (value: T) => string,
) => {
  const draft = useSettingsDraft(path, savedText, parse, serialize);
  const setFileState = useEditorStatus((state) => state.setFileState);
  const latest = useRef(draft);
  useEffect(() => {
    latest.current = draft;
  });

  const save = useCallback(async () => {
    const current = latest.current;
    if (!current.isDirty) return;
    setFileState(path, { saving: true });
    try {
      await current.save();
      setFileState(path, { failed: false });
    } catch (error) {
      if (isStaleVersion(error)) {
        current.reset();
        showInfoToast({ description: tStatic(FUNCTION_APP_MODULE, "SETTINGS_TAB.STALE") });
      } else {
        setFileState(path, { failed: true });
        showErrorToast({ errors: errorInfo(error).message ?? tStatic(FUNCTION_APP_MODULE, "FILES.SAVE_FAILED") });
      }
    } finally {
      setFileState(path, { saving: false });
    }
  }, [path, setFileState]);

  useEffect(() => {
    setFileState(path, { dirty: draft.isDirty });
    if (!draft.isDirty) return undefined;
    const timer = setTimeout(() => {
      save().catch(() => undefined);
    }, SETTINGS_SAVE_MS);
    return () => clearTimeout(timer);
  }, [draft.value, draft.isDirty, path, save, setFileState]);

  useEffect(() => {
    const unregister = registerDraftFlush(`settings:${path}`, save);
    return () => {
      unregister();
      save().catch(() => undefined);
    };
  }, [path, save]);

  return draft;
};
