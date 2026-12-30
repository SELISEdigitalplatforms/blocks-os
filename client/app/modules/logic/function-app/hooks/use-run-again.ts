import { useQueryClient } from "@tanstack/react-query";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import type { IRunRow } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { playgroundCallOf } from "@/modules/logic/function-app/components/runs-panel/playground-replays";
import { FUNCTION_APP_MODULE, FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionCall } from "@/modules/logic/function-app/hooks/use-function-call";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** "Run again": sends the Playground call of this run once more from the browser. */
export const useRunAgain = (row: IRunRow) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const queryClient = useQueryClient();
  const call = useFunctionCall();
  const saved = playgroundCallOf(row.requestId);
  const run = () => {
    if (!saved) return;
    call.mutate(saved.input, {
      onSuccess: (result) => {
        showInfoToast({ description: t("RUNS_PANEL.RERUN_DONE", { status: result.status }) });
        queryClient.invalidateQueries({ queryKey: [FUNCTION_APP_QUERY_KEY, "monitor"] }).catch(() => undefined);
      },
      onError: (error) => showErrorToast({ errors: errorInfo(error).message ?? t("RUNS_PANEL.RERUN_FAILED") }),
    });
  };
  return { available: saved !== null, run, isPending: call.isPending };
};
