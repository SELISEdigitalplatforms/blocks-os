import { useCallback, useEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { toast } from "@/hooks/use-toast";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import { refreshLanguageKeyLists } from "@/modules/localization/hooks/language-key-list-cache";
import { refreshPublishStatus } from "@/modules/localization/hooks/use-publish-status";
import {
  fetchKeyTranslationBaseline,
  useTranslateKeyWithPolling,
  type KeyTranslationJob,
  type KeyTranslationOutcome,
} from "@/modules/localization/hooks/use-language-manager";
import { useNotificationListener } from "@/modules/localization/notification";

const LOCALIZATION_LANGUAGE_TABLE_MODULE = "localization.language-table";

/** "Translating..." markers of a bulk job are cleared after this long, event or not. */
export const BULK_TRANSLATION_MARKER_MS = 60_000;
/** A bulk or Translate All job refreshes the lists on every matching event for this long. */
export const TRANSLATION_JOB_EVENT_WINDOW_MS = 30 * 60_000;

/** The `ResponseKey` the server sends with a Translate All completion. */
export const TRANSLATE_ALL_RESPONSE_KEY = "Translate All";
/** The `ResponseKey` the server sends with a single-key or bulk completion. */
export const TRANSLATE_KEY_RESPONSE_KEY = "Translate Key";

let nextBulkJobId = 0;

export type BulkTranslationJobKind = "keys" | "all";

export interface BulkTranslationJob {
  id: string;
  kind: BulkTranslationJobKind;
  keyIds: string[];
  startedAt: number;
}

const parseObject = (value: unknown): Record<string, unknown> | null => {
  if (!value) return null;
  if (typeof value === "object") return value as Record<string, unknown>;
  if (typeof value !== "string") return null;
  try {
    const parsed = JSON.parse(value);
    return parsed && typeof parsed === "object" ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
};

const getString = (source: Record<string, unknown> | null | undefined, keys: string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "string" && value.trim()) return value;
  }
  return undefined;
};

/**
 * Which kind of translate job a `translate-all` event reports, read as tolerantly as the import
 * listener reads its notifications: `ResponseKey` on the payload, else on the notification.
 * A missing or unknown key could be either kind.
 */
export const getTranslateEventKind = (
  notificationData: unknown,
): BulkTranslationJobKind | "any" => {
  const root = parseObject(notificationData);
  const notification = parseObject(root?.message ?? root?.Message) ?? root;
  const payload = parseObject(notification?.payload ?? notification?.Payload);
  const responseKey =
    getString(payload, ["responseKey", "ResponseKey"]) ??
    getString(notification, ["responseKey", "ResponseKey"]);
  if (responseKey === TRANSLATE_ALL_RESPONSE_KEY) return "all";
  if (responseKey === TRANSLATE_KEY_RESPONSE_KEY) return "keys";
  return "any";
};

const withoutKeys = (keys: Set<string>, keyIds: Iterable<string>) => {
  const next = new Set(keys);
  let changed = false;
  for (const keyId of keyIds) changed = next.delete(keyId) || changed;
  return changed ? next : keys;
};

/** The jobs with `job` replacing any earlier job of the same key. */
const withKeyJob = (jobs: KeyTranslationJob[], job: KeyTranslationJob) => [
  ...jobs.filter((current) => current.keyId !== job.keyId),
  job,
];

interface UseTranslationJobsOptions {
  tenantId: string;
  defaultLanguageCode: string;
  /** Scrolls the All view to its top after it was reset to its first chunk. */
  onAllViewReset?: () => void;
}

/**
 * The key table's translate state: which rows show "Translating...", the single-key jobs polled per
 * key, and the bulk / Translate All jobs whose completion event refreshes the lists.
 */
export const useTranslationJobs = ({
  tenantId,
  defaultLanguageCode,
  onAllViewReset,
}: Readonly<UseTranslationJobsOptions>) => {
  const queryClient = useQueryClient();
  const [translatingKeys, setTranslatingKeys] = useState<Set<string>>(() => new Set());
  const [keyJobs, setKeyJobs] = useState<KeyTranslationJob[]>([]);
  // Bulk windows do not render anything; they only decide what an event refreshes.
  const bulkJobsRef = useRef<BulkTranslationJob[]>([]);
  const markerTimersRef = useRef(new Set<ReturnType<typeof setTimeout>>());

  useEffect(() => {
    const timers = markerTimersRef.current;
    return () => {
      for (const timer of timers) clearTimeout(timer);
      timers.clear();
    };
  }, []);

  const onKeySettled = useCallback(
    (keyId: string, outcome: KeyTranslationOutcome) => {
      setKeyJobs((jobs) => jobs.filter((job) => job.keyId !== keyId));
      setTranslatingKeys((keys) => withoutKeys(keys, [keyId]));
      // A finished translation is a change waiting for Publish Changes.
      void refreshPublishStatus(queryClient);
      if (outcome === "timedOut") {
        toast({
          variant: "info",
          title: tStatic(
            LOCALIZATION_LANGUAGE_TABLE_MODULE,
            "LANGUAGE_TABLE.PROCESSING_TRANSLATION",
          ),
          description: tStatic(
            LOCALIZATION_LANGUAGE_TABLE_MODULE,
            "LANGUAGE_TABLE.TRANSLATION_STILL_RUNNING",
          ),
        });
      }
    },
    [queryClient],
  );

  const { checkNow } = useTranslateKeyWithPolling(keyJobs, tenantId, onKeySettled);

  /**
   * Fetches the key's baseline before its translate request is sent. Returns the function that
   * registers the job once the request was accepted; it does nothing when no job can be tracked
   * (the baseline fetch failed, or the key has no default-language text the server would translate).
   */
  const startKeyJob = useCallback(
    async (keyId: string): Promise<() => void> => {
      const job = await fetchKeyTranslationBaseline(
        queryClient,
        tenantId,
        keyId,
        defaultLanguageCode,
      );
      if (!job) return () => {};
      return () => {
        setKeyJobs((jobs) => withKeyJob(jobs, job));
        setTranslatingKeys((keys) => new Set(keys).add(keyId));
      };
    },
    [queryClient, tenantId, defaultLanguageCode],
  );

  /** Registers an accepted bulk (`keys`) or Translate All (`all`) job. */
  const startBulkJob = useCallback((kind: BulkTranslationJobKind, keyIds: string[]) => {
    nextBulkJobId += 1;
    const job: BulkTranslationJob = {
      id: `${kind}-${nextBulkJobId}`,
      kind,
      keyIds: [...keyIds],
      startedAt: Date.now(),
    };
    bulkJobsRef.current = [...bulkJobsRef.current, job];
    if (job.keyIds.length === 0) return;

    setTranslatingKeys((keys) => {
      const next = new Set(keys);
      for (const keyId of job.keyIds) next.add(keyId);
      return next;
    });
    const timer = setTimeout(() => {
      markerTimersRef.current.delete(timer);
      setTranslatingKeys((keys) => withoutKeys(keys, job.keyIds));
    }, BULK_TRANSLATION_MARKER_MS);
    markerTimersRef.current.add(timer);
  }, []);

  const handleTranslateEvent = useCallback(
    (notificationData: unknown) => {
      const now = Date.now();
      // Windows close only by time, so a stray event never uses up the refresh a job needs.
      const openJobs = bulkJobsRef.current.filter(
        (job) => now - job.startedAt < TRANSLATION_JOB_EVENT_WINDOW_MS,
      );
      bulkJobsRef.current = openJobs;

      const eventKind = getTranslateEventKind(notificationData);
      const matches = (kind: BulkTranslationJobKind) =>
        (eventKind === kind || eventKind === "any") && openJobs.some((job) => job.kind === kind);
      const matchesAll = matches("all");
      const matchesKeys = matches("keys");

      if (matchesAll || matchesKeys) {
        refreshLanguageKeyLists(queryClient, "reset");
        onAllViewReset?.();
      } else {
        // Someone else's job (another tab, a single key): paged lists and details only.
        refreshLanguageKeyLists(queryClient, "keep");
      }
      void queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      void refreshPublishStatus(queryClient);

      if (matchesKeys) {
        const keyIds = openJobs.filter((job) => job.kind === "keys").flatMap((job) => job.keyIds);
        setTranslatingKeys((keys) => withoutKeys(keys, keyIds));
      }
      // A single-key event names no key: each pending key is checked once.
      checkNow();
    },
    [queryClient, onAllViewReset, checkNow],
  );

  useNotificationListener("translate-all", handleTranslateEvent);

  return { translatingKeys, startKeyJob, startBulkJob };
};
