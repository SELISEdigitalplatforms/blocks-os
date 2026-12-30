import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { SDK_PACKAGE } from "@/modules/logic/function-app/constants/sdk-types";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { checkBeforeAdd } from "@/modules/logic/function-app/hooks/use-package-scan";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { pickLatestVersion } from "@/modules/logic/function-app/utils/package-version";

/** Adds a package at its newest version (the editor's quick fix and the "Add" buttons share it). */
export const useAddLatestPackage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const list = usePackageList();
  const [adding, setAdding] = useState<string | null>(null);
  const latestOf = async (name: string) => {
    const version = pickLatestVersion(await functionAppService.getPackageVersions(name));
    if (!version) throw new Error(t("PACKAGES.NO_VERSION"));
    return version;
  };
  const addLatest = async (name: string) => {
    setAdding(name);
    try {
      const version = await latestOf(name);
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
      const version = await latestOf(SDK_PACKAGE);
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
