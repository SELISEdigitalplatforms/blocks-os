import { Navigate, useParams } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { middlewarePathIn } from "@/modules/logic/function-app/utils/workspace";

/**
 * Old link to one middleware (`functions/-/middleware/<name>`): middleware now opens in the Functions workbench, where
 * its code and its settings tab live, so the link lands there with the middleware's file open.
 */
export const MiddlewarePage = () => {
  const { name = "" } = useParams();
  const scoped = useScopedPath();
  const { data: workspace, isLoading } = useWorkspace();
  if (isLoading) return <LogicPageFallback />;
  const file = encodeURIComponent(middlewarePathIn(workspace, name));
  return <Navigate replace to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?file=${file}`} />;
};
