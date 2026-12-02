import { Navigate, useParams } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionPathIn } from "@/modules/logic/function-app/utils/workspace";

/**
 * Old link to one function (`functions/<id>`): the function now opens in the Functions workbench, where its code and
 * its settings tab live, so the link lands there with the function's file open.
 */
export const AppFunctionDetailPage = () => {
  const { functionId = "" } = useParams();
  const scoped = useScopedPath();
  const { data: workspace, isLoading } = useWorkspace();
  if (isLoading) return <LogicPageFallback />;
  const file = encodeURIComponent(functionPathIn(workspace, functionId));
  return <Navigate replace to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?file=${file}`} />;
};
