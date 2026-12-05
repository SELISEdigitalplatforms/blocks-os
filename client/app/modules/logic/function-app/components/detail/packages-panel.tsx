import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { SDK_PACKAGE } from "@/modules/logic/function-app/constants/blocked-modules";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { checkBeforeAdd } from "@/modules/logic/function-app/hooks/use-package-scan";
import { packagesIn } from "@/modules/logic/function-app/utils/code-scan";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** Packages a file imports that are not in the workspace list (Node built-ins and `@lib/…` never count). */
export const missingPackages = (code: string, installed: Record<string, string>) =>
  packagesIn(code).filter((name) => !Object.hasOwn(installed, name));

/** Adds a package at its newest version (the editor's quick fix and the "Add" buttons share it). */
export const useAddLatestPackage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const list = usePackageList();
  const [adding, setAdding] = useState<string | null>(null);
  const addLatest = async (name: string) => {
    setAdding(name);
    try {
      const versions = await functionAppService.getPackageVersions(name);
      const version = versions.latest ?? versions.versions.at(-1);
      if (!version) throw new Error(t("PACKAGES.NO_VERSION"));
      if (await checkBeforeAdd(name, version)) await list.add(name, version);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("PACKAGES.ADD_FAILED") });
    } finally {
      setAdding(null);
    }
  };
  /** One click: the old SDK package name is replaced by the current one (at its newest version). */
  const replaceSdk = async (oldName: string) => {
    setAdding(oldName);
    try {
      const versions = await functionAppService.getPackageVersions(SDK_PACKAGE);
      const version = versions.latest ?? versions.versions.at(-1);
      if (!version) throw new Error(t("PACKAGES.NO_VERSION"));
      if (!(await checkBeforeAdd(SDK_PACKAGE, version))) return;
      await list.replace(oldName, SDK_PACKAGE, version);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("PACKAGES.REPLACE_SDK_FAILED") });
    } finally {
      setAdding(null);
    }
  };
  return { ...list, adding, addLatest, replaceSdk };
};
