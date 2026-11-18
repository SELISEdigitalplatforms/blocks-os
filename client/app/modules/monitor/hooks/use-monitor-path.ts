import { useScopedPath } from "@seliseblocks/genesis-os/hooks";

/** The monitor area's segment under the environment route: `/app/:itemId/monitor/...`. */
export const MONITOR_SEGMENT = "monitor";

/**
 * Like genesis `useScopedPath`, inside the monitor area: `sub` → `/app/:itemId/monitor/<sub>`. The old
 * console lived at `/app/:itemId/<sub>`; its sub-paths are unchanged.
 */
export const useMonitorPath = () => {
  const scoped = useScopedPath();
  return (sub: string) => scoped(`${MONITOR_SEGMENT}/${sub.replace(/^\/+/, "")}`);
};
