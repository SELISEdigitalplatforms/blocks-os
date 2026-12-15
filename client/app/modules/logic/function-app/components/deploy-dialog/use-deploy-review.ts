import { useMemo } from "react";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useCommit, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { configNamesIn, secretNamesIn } from "@/modules/logic/function-app/utils/code-scan";
import { changeCount, isSourceFile } from "@/modules/logic/function-app/utils/workspace";
import { missingValues, versionNumbers, versionsSinceLive } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useDiffSummary, useVersionFiles, useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { useConfigStatus } from "@/modules/logic/function-app/hooks/use-config-status";
import { useNotificationConfigs } from "@/modules/logic/function-app/hooks/use-notification-configs";
import { notificationNamesIn, notificationWarnings } from "@/modules/logic/function-app/utils/notify-scan";

/** A saved version with its number ("v13"), from the loaded list or read on its own. */
export const useVersionInfo = (commitId: string | null | undefined) => {
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const listed = versions?.items.find((item) => item.id === commitId);
  const { data: single } = useCommit(listed ? null : commitId);
  const numbers = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0);
  return { commit: listed ?? single ?? null, number: commitId ? (numbers.get(commitId) ?? null) : null };
};

/** Config values and secrets the version's code reads that have no value (a warning; the deploy still works). */
const useMissingValues = (commitId: string | null) => {
  const { data: files } = useVersionFiles(commitId);
  const { names, secrets } = useMemo(() => {
    const code = (files ?? [])
      .filter((file) => isSourceFile(file.path) && file.newContent)
      .map((file) => file.newContent as string)
      .join("\n");
    return { names: configNamesIn(code), secrets: secretNamesIn(code) };
  }, [files]);
  const { data: status } = useConfigStatus(names, secrets, { enabled: !!files });
  return missingValues(status, names, secrets);
};

/** Notification names the version sends with `ctx.notify` that will not send: unknown, built-in or turned off (a warning). */
const useNotificationWarnings = (commitId: string | null) => {
  const { data: files } = useVersionFiles(commitId);
  const names = useMemo(() => {
    const found = new Set<string>();
    (files ?? []).filter((file) => isSourceFile(file.path) && file.newContent).forEach((file) => notificationNamesIn(file.newContent as string).forEach((name) => found.add(name)));
    return [...found].sort((a, b) => a.localeCompare(b));
  }, [files]);
  const { data: configs } = useNotificationConfigs({ enabled: names.length > 0 });
  return useMemo(() => (configs ? notificationWarnings(names, configs) : []), [configs, names]);
};

/** Everything the deploy review shows for the picked version. */
export const useDeployReview = (commitId: string | null) => {
  const { data: versions, isLoading, isError } = useVersions(VERSIONS_PAGE);
  const { data: settings } = useFunctionAppSettings();
  const { data: copy } = useWorkspace();
  const list = versions?.items ?? [];
  const selected = list.find((item) => item.id === commitId) ?? null;
  const liveId = settings?.deployedCommitId ?? null;
  const { data: files } = useDiffSummary({ from: selected?.parentId, to: commitId }, { enabled: !!selected });
  const missing = useMissingValues(commitId);
  const notifications = useNotificationWarnings(commitId);
  return {
    versions: list,
    numbers: versionNumbers(list, versions?.totalCount ?? 0),
    isLoading,
    isError,
    selected,
    liveId,
    sinceLive: commitId ? versionsSinceLive(list, commitId, liveId) : [],
    files: files ?? [],
    unsaved: changeCount(copy),
    missing,
    notifications,
  };
};
