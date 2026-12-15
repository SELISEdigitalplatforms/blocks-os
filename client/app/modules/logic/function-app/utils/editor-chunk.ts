import { useSyncExternalStore } from "react";

/** `idle`: nobody started the load (nothing to wait for). A failed load counts as done: the editors show their own failure. */
export type EditorChunkStatus = "idle" | "loading" | "ready";

let status: EditorChunkStatus = "idle";
const listeners = new Set<() => void>();

const setStatus = (next: EditorChunkStatus) => {
  status = next;
  listeners.forEach((listener) => listener());
};

/** The route starts loading the Monaco chunk next to the page chunk and the workspace; the page follows its state. */
export const trackEditorChunk = (load: Promise<unknown>) => {
  if (status !== "idle") return;
  setStatus("loading");
  load.then(
    () => setStatus("ready"),
    () => setStatus("ready"),
  );
};

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
};

export const useEditorChunkStatus = () =>
  useSyncExternalStore(
    subscribe,
    () => status,
    () => status,
  );
