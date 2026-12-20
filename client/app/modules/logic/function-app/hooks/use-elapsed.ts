import { useEffect, useState } from "react";

/** Milliseconds since the deploy started, ticking while it runs. */
export const useElapsed = (startedAt: string | undefined, running: boolean) => {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!running) return undefined;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [running]);
  return startedAt ? Math.max(0, now - Date.parse(startedAt)) : 0;
};
