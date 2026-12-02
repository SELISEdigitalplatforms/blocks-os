import { useState } from "react";
import { parseAsString, useQueryState } from "nuqs";
import { useT } from "@seliseblocks/genesis-os";
import { RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { EmptyWorkspace } from "@/modules/logic/function-app/components/empty-workspace/empty-workspace";
import { FunctionsHeader } from "@/modules/logic/function-app/components/functions-header/functions-header";
import { NewFunctionDialog } from "@/modules/logic/function-app/components/new-function-dialog/new-function-dialog";
import { Workbench } from "@/modules/logic/function-app/components/workbench/workbench";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionFile, functionIds, middlewareNames } from "@/modules/logic/function-app/utils/workspace";

const LoadError = ({ onRetry }: Readonly<{ onRetry: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card className="flex flex-1 flex-col items-center justify-center gap-3 p-10 text-center">
      <p className="text-sm font-semibold">{t("LIST.ERROR_TITLE")}</p>
      <p className="max-w-md text-xs text-medium-emphasis">{t("LIST.ERROR_TEXT")}</p>
      <Button variant="outline" size="sm" className="gap-1.5" onClick={onRetry}>
        <RotateCcw className="h-3.5 w-3.5" />
        <span>{t("common:RETRY")}</span>
      </Button>
    </Card>
  );
};

/**
 * The Functions page: OS page header (status, Import · Playground · History · Deploy) and the workbench filling the
 * rest. With no functions or middleware yet it shows the "create your first function" state instead. `?file=<path>`
 * opens that file (older links to the list, middleware or packages pages land here too).
 */
export const FunctionsPage = () => {
  const { data: workspace, isError, refetch } = useWorkspace();
  const [fileParam] = useQueryState("file", parseAsString);
  const [created, setCreated] = useState<string | null>(null);
  const [isNewOpen, setIsNewOpen] = useState(false);
  const isEmpty = !!workspace && functionIds(workspace).length === 0 && middlewareNames(workspace).length === 0;

  const body = () => {
    if (isError) return <LoadError onRetry={() => refetch()} />;
    if (isEmpty) return <EmptyWorkspace onNewFunction={() => setIsNewOpen(true)} />;
    return <Workbench className="flex-1" initialFile={created ?? fileParam} />;
  };

  return (
    <section className="flex h-[calc(100dvh-60px)] min-h-[560px] flex-col p-4">
      <FunctionsHeader />
      {body()}
      <NewFunctionDialog open={isNewOpen} onOpenChange={setIsNewOpen} onCreated={(id) => setCreated(functionFile(id))} />
    </section>
  );
};
