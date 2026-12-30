import { packagesIn } from "@/modules/logic/function-app/utils/code-scan";

/** Packages a file imports that are not in the workspace list (Node built-ins and `@lib/…` never count). */
export const missingPackages = (code: string, installed: Record<string, string>) =>
  packagesIn(code).filter((name) => !Object.hasOwn(installed, name));
