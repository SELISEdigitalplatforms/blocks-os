import { useWorkspaceChanges } from "@/modules/logic/function-app/components/settings-editor/hooks/use-workspace-changes";
import {
  addToPhase,
  middlewareOps,
  moveInPhase,
  moveToPhase,
  reorderPhase,
  type MiddlewareChanges,
} from "@/modules/logic/function-app/components/settings-editor/model/middleware-order";
import type { IMiddlewareEntry, MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

/** Order and phase changes of middleware, each written as one batch of middleware settings files. */
export const useMiddlewareOrder = (all: readonly IMiddlewareEntry[], snapshot: ReadonlyMap<string, string>) => {
  const { apply, isPending } = useWorkspaceChanges();
  const write = (changes: MiddlewareChanges) => apply(middlewareOps(changes, snapshot));
  return {
    isPending,
    reorder: (phase: MiddlewarePhase, names: readonly string[]) => write(reorderPhase(all, phase, names)),
    move: (phase: MiddlewarePhase, name: string, delta: -1 | 1) => write(moveInPhase(all, phase, name, delta)),
    moveTo: (entry: IMiddlewareEntry, from: MiddlewarePhase, to: MiddlewarePhase) => write(moveToPhase(entry, from, to)),
    addTo: (entry: IMiddlewareEntry, phase: MiddlewarePhase) => write(addToPhase(entry, phase)),
    write,
  };
};
