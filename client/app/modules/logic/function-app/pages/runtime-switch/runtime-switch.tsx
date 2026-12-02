import type { ReactNode } from "react";
import { Navigate } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { useFunctionRuntime } from "@/modules/logic/function-app/hooks/use-function-app-settings";

/**
 * Picks the functions screens by the tenant's runtime: `pods` gets the Function App screens, every other tenant
 * keeps the old screens unchanged. Nothing renders until the runtime is known, so the wrong page never flashes.
 */
export const RuntimeSwitch = ({ old, pods }: { old: ReactNode; pods: ReactNode }) => {
  const { runtime, isLoading } = useFunctionRuntime();
  if (isLoading) return <LogicPageFallback />;
  return runtime === "pods" ? pods : old;
};

/** A Function App-only page: tenants on the old runtime are sent back to the functions list. */
export const PodsOnly = ({ children }: { children: ReactNode }) => {
  const scoped = useScopedPath();
  return <RuntimeSwitch old={<Navigate to={scoped("functions")} replace />} pods={children} />;
};
