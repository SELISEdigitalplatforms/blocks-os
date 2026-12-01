/** Command on Apple platforms; Control on Windows and Linux. */
export const isApplePlatform = (): boolean =>
  typeof navigator !== "undefined" && /Mac|iPod|iPhone|iPad/.test(navigator.platform || "");
