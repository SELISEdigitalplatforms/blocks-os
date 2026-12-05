import { useEffect, useState } from "react";

/** False on the first render, true once the browser is idle after the first paint: for work the screen does not wait for. */
export const useIdleReady = () => {
  const [ready, setReady] = useState(false);
  useEffect(() => {
    const idle = globalThis.requestIdleCallback;
    if (typeof idle === "function") {
      const handle = idle(() => setReady(true), { timeout: 1_000 });
      return () => globalThis.cancelIdleCallback(handle);
    }
    const timer = setTimeout(() => setReady(true), 50);
    return () => clearTimeout(timer);
  }, []);
  return ready;
};
