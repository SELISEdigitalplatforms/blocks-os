import { useCallback, useMemo, useState } from "react";
import { createStorage } from "@seliseblocks/genesis-os/utils";

type UsageRecord = { count: number; lastUsedAt: number };
type UsageMap = Record<string, UsageRecord>;

const storage = createStorage("local", { prefix: "commandPalette" });
const USAGE_KEY = "usage";

/** Past this many entries the oldest are dropped, so the record cannot grow without bound. */
const MAX_TRACKED = 60;

const HOUR = 60 * 60 * 1000;
const DAY = 24 * HOUR;

/**
 * Mozilla's frecency shape: how often, weighted by how recently.
 *
 * Buckets rather than a smooth decay so the ordering is predictable — a command used twice
 * today stays above one used ten times last month, and the list does not quietly reshuffle
 * between two openings of the palette a minute apart.
 */
const recencyWeight = (lastUsedAt: number): number => {
  const age = Date.now() - lastUsedAt;
  if (age < HOUR) return 100;
  if (age < DAY) return 70;
  if (age < 7 * DAY) return 50;
  if (age < 30 * DAY) return 30;
  return 10;
};

const readUsage = (): UsageMap => storage.get<UsageMap>(USAGE_KEY) ?? {};

const score = (record: UsageRecord): number => record.count * recencyWeight(record.lastUsedAt);

export type CommandFrecency = {
  /** Highest-scoring command ids first. Ids the caller no longer knows are its own to ignore. */
  rank: (ids: string[], limit: number) => string[];
  record: (id: string) => void;
};

export function useCommandFrecency(): CommandFrecency {
  const [usage, setUsage] = useState<UsageMap>(readUsage);

  const record = useCallback((id: string) => {
    setUsage((previous) => {
      const existing = previous[id];
      const next: UsageMap = {
        ...previous,
        [id]: { count: (existing?.count ?? 0) + 1, lastUsedAt: Date.now() },
      };

      const entries = Object.entries(next);
      const trimmed =
        entries.length <= MAX_TRACKED
          ? next
          : Object.fromEntries(
              entries.sort(([, a], [, b]) => b.lastUsedAt - a.lastUsedAt).slice(0, MAX_TRACKED),
            );

      storage.set(USAGE_KEY, trimmed);
      return trimmed;
    });
  }, []);

  const rank = useCallback(
    (ids: string[], limit: number) =>
      ids
        .filter((id) => usage[id])
        .sort((a, b) => score(usage[b] as UsageRecord) - score(usage[a] as UsageRecord))
        .slice(0, limit),
    [usage],
  );

  // Memoised because the palette binds its global shortcut listener against this object; a
  // fresh one each render would tear down and re-register that listener on every keystroke.
  return useMemo(() => ({ rank, record }), [rank, record]);
}
