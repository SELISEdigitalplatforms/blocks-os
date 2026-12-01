import { tStatic } from "@seliseblocks/genesis-os";

export const consoleText = (key: string, values?: Record<string, string | number>) =>
  tStatic("os.console", key, values);
