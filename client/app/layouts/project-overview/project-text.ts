import { tStatic } from "@seliseblocks/genesis-os";

export const projectText = (key: string, values?: Record<string, string | number>) =>
  tStatic("os.project-layout", key, values);
