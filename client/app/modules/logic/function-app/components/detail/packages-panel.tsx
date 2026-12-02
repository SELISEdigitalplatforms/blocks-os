import { useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2, Plus, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { NpmSearchCard } from "@/modules/logic/function-app/components/packages/npm-search-card";
import { VersionPicker } from "@/modules/logic/function-app/components/packages/version-picker";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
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
      await list.add(name, version);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("PACKAGES.ADD_FAILED") });
    } finally {
      setAdding(null);
    }
  };
  return { ...list, adding, addLatest };
};

/** "Packages" beside the editor: what this file imports, npm search, and the workspace list. */
export const PackagesPanel = ({ code, list }: { code: string; list: ReturnType<typeof useAddLatestPackage> }) => {
  const { addLatest, adding } = list;
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const imported = packagesIn(code);
  const names = Object.keys(list.packages).sort((a, b) => a.localeCompare(b));

  return (
    <div className="flex flex-col gap-3">
      <Card>
        <CardContent className="flex flex-col gap-2 p-4">
          <span className="text-sm font-semibold">{t("PACKAGES.USED_BY_FILE")}</span>
          {imported.length === 0 && <p className="text-xs text-medium-emphasis">{t("PACKAGES.FILE_IMPORTS_NONE")}</p>}
          <ul className="flex flex-col divide-y rounded-md border">
            {imported.map((name) => {
              const version = list.packages[name];
              return (
                <li key={name} className="flex items-center justify-between gap-2 px-3 py-2 text-xs">
                  <code className="font-mono">{name}</code>
                  {version ? (
                    <span className="text-green-700">{t("PACKAGES.INSTALLED_AT", { version })}</span>
                  ) : (
                    <span className="flex items-center gap-2">
                      <span className="text-warning-800">{t("PACKAGES.MISSING")}</span>
                      <Button size="sm" className="h-7 gap-1" onClick={() => addLatest(name)} disabled={adding !== null || list.isSaving}>
                        {adding === name ? <Loader2 className="h-3 w-3 animate-spin" /> : <Plus className="h-3 w-3" />}
                        {t("PACKAGES.ADD")}
                      </Button>
                    </span>
                  )}
                </li>
              );
            })}
          </ul>
        </CardContent>
      </Card>
      <NpmSearchCard installed={list.packages} onAdd={(hit) => list.add(hit.name, hit.version)} isSaving={list.isSaving} />
      <p className="text-xs text-medium-emphasis">{t("PACKAGES.SHARED_HINT")}</p>
      <Card>
        <CardContent className="flex flex-col gap-2 p-4">
          <div className="flex items-center justify-between">
            <span className="text-sm font-semibold">{t("PACKAGES.INSTALLED_HERE")}</span>
            <Link to={scoped(FUNCTION_APP_ROUTES.PACKAGES)} className="text-xs font-semibold text-primary hover:underline">
              {t("PACKAGES.ALL")}
            </Link>
          </div>
          {names.length === 0 && <p className="text-xs text-medium-emphasis">{t("PACKAGES.NONE")}</p>}
          <ul className="flex flex-col divide-y rounded-md border">
            {names.map((name) => (
              <li key={name} className="flex items-center justify-between gap-2 px-3 py-1.5">
                <span className="flex min-w-0 items-center gap-2">
                  <code className="truncate font-mono text-xs">{name}</code>
                  {list.added.has(name) && <ChangeMark mark="A" />}
                </span>
                <span className="flex items-center gap-1">
                  <VersionPicker name={name} installed={list.packages[name]} onPick={(version) => list.setVersion(name, version)} disabled={list.isSaving} />
                  <Button
                    variant="ghost"
                    size="icon"
                    className="h-7 w-7"
                    aria-label={t("PACKAGES.REMOVE", { name })}
                    disabled={list.isSaving || imported.includes(name)}
                    title={imported.includes(name) ? t("PACKAGES.IN_USE") : undefined}
                    onClick={() => list.remove(name)}
                  >
                    <X className="h-3.5 w-3.5" />
                  </Button>
                </span>
              </li>
            ))}
          </ul>
        </CardContent>
      </Card>
    </div>
  );
};
