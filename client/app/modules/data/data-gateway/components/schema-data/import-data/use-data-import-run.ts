import { useCallback, useEffect, useRef, useState } from "react";
import { v4 as uuidv4 } from "uuid";
import { useDataImport } from "@/modules/data/data-gateway/hooks/use-configuration";
import type { DataImportResult } from "@/modules/data/data-gateway/models/data-import";
import { parseDataImportNotification } from "@/modules/data/data-gateway/utils/data-import-notification";
import { useNotificationListener } from "@/modules/data/hooks/use-notification-listener";
import {
  startRefusalOf,
  type StartRefusal,
} from "@/modules/data/data-gateway/components/schema-data/import-data/import-texts";

/** The `data-import` notification (#385 §6.4). */
export const DATA_IMPORT_NOTIFICATION = "data-import";

export type StartOutcome = { ok: true } | { ok: false; refusal: StartRefusal };

export interface DataImportRun {
  /** The running import's file id, or null when nothing runs. */
  running: { correlationId: string; fileId: string } | null;
  /** The last failed import's result, shown by the modal until a new file is chosen or an import starts. */
  failure: DataImportResult | null;
  /** Calls the endpoint for an uploaded file; on 200 the import is running and its notification is awaited. */
  start: (fileId: string) => Promise<StartOutcome>;
  clearFailure: () => void;
}

interface Options {
  schemaName: string;
  onSuccess: (result: DataImportResult) => void;
  onFailure: (result: DataImportResult) => void;
}

/**
 * The Data tab's import state (T5): the running import, its last failure and the `data-import` listener. It lives as
 * long as the tab, so closing the modal keeps listening (C10); leaving the tab ends it (C15).
 */
export function useDataImportRun({ schemaName, onSuccess, onFailure }: Options): DataImportRun {
  const { mutateAsync: importData } = useDataImport();
  const [running, setRunning] = useState<DataImportRun["running"]>(null);
  const [failure, setFailure] = useState<DataImportResult | null>(null);
  // Set before the request, so a notification that arrives before the endpoint's answer is not missed.
  const correlationRef = useRef<string | null>(null);
  // Each correlation id is handled once, even if its notification arrives twice (C8).
  const handledRef = useRef(new Set<string>());
  const callbacksRef = useRef({ onSuccess, onFailure });
  useEffect(() => {
    callbacksRef.current = { onSuccess, onFailure };
  });

  const handleNotification = useCallback((notificationData: unknown) => {
    const result = parseDataImportNotification(notificationData);
    // Another import's notification, or one the tab cannot read, changes nothing (C7).
    if (!result) return;
    if (result.correlationId !== correlationRef.current) return;
    if (handledRef.current.has(result.correlationId)) return;
    handledRef.current.add(result.correlationId);
    correlationRef.current = null;
    setRunning(null);
    if (result.isSuccess) {
      callbacksRef.current.onSuccess(result);
    } else {
      setFailure(result);
      callbacksRef.current.onFailure(result);
    }
  }, []);
  useNotificationListener(DATA_IMPORT_NOTIFICATION, handleNotification);

  const start = useCallback(
    async (fileId: string): Promise<StartOutcome> => {
      const correlationId = uuidv4();
      correlationRef.current = correlationId;
      setFailure(null);
      try {
        await importData({ schemaName, fileId, messageCoRelationId: correlationId });
      } catch (error) {
        if (correlationRef.current === correlationId) correlationRef.current = null;
        return { ok: false, refusal: startRefusalOf(error) };
      }
      // The result may already have arrived; it is then handled and nothing is running.
      if (!handledRef.current.has(correlationId)) setRunning({ correlationId, fileId });
      return { ok: true };
    },
    [importData, schemaName],
  );

  const clearFailure = useCallback(() => setFailure(null), []);

  return { running, failure, start, clearFailure };
}
