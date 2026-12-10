import { useState } from "react";
import { ArrowUpCircle, CircleX, Loader2, Plus, Replace, Search, Trash2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { OLD_SDK_PACKAGE, SDK_PACKAGE } from "@/modules/logic/function-app/constants/sdk-types";
import { isBlockedModule, useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useAddLatestPackage } from "@/modules/logic/function-app/components/detail/packages-panel";
import { VersionPicker } from "@/modules/logic/function-app/components/packages/version-picker";
import { PackageRiskDot, PackageRiskNote } from "@/modules/logic/function-app/components/packages/package-risk-note";
import { packageUsage, usePackageSearch } from "@/modules/logic/function-app/hooks/use-packages";
import { usePackageScan } from "@/modules/logic/function-app/hooks/use-package-scan";
import { isBlocked } from "@/modules/logic/function-app/utils/package-risk";

const PackageSearch = ({ installed, onAdd, disabled }: Readonly<{ installed: Record<string, string>; onAdd: (name: string, version: string) => void; disabled: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState("");
  const search = usePackageSearch(text);
  const hits = (search.data ?? []).filter((hit) => !Object.hasOwn(installed, hit.name)).slice(0, 8);
  const scan = usePackageScan(hits);
  const add = (name: string, version: string) => {
    onAdd(name, version);
    setText("");
  };
  return (
    <div className="se-field">
      <div className="se-search-box max-w-md">
        <Search size={14} aria-hidden />
        <input
          className="se-input"
          type="search"
          value={text}
          placeholder={t("SETTINGS_TAB.ADD_PACKAGE")}
          aria-label={t("SETTINGS_TAB.ADD_PACKAGE")}
          onChange={(event) => setText(event.target.value)}
        />
      </div>
      {search.isFetching && <span className="se-hint">{t("PACKAGES.SEARCHING")}</span>}
      {hits.length > 0 && (
        <ul className="se-results max-w-md">
          {hits.map((hit) => {
            const warning = scan.warningOf(hit.name, hit.version);
            return (
              <li key={hit.name}>
                <button type="button" disabled={disabled || isBlocked(warning)} onClick={() => add(hit.name, hit.version)}>
                  <span className="se-mono">{hit.name}</span>
                  <span className="se-hint se-mono">{hit.version}</span>
                </button>
                <PackageRiskNote warning={warning} disabled={disabled} onUse={(version) => add(hit.name, version)} />
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
};

const MAX_FILES_SHOWN = 3;

/** The files that import a package, as a short line ("a.ts, b.ts +2"); "Not used yet" when none does. */
const ImportedBy = ({ files }: Readonly<{ files: readonly string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (files.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NOT_USED_YET")}</span>;
  const shown = files.slice(0, MAX_FILES_SHOWN).map((file) => file.split("/").at(-1));
  const more = files.length - shown.length;
  return (
    <span className="se-hint se-mono truncate" title={files.join("\n")}>
      {t("SETTINGS_TAB.IMPORTED_BY", { files: shown.join(", ") })}
      {more > 0 ? ` +${more}` : ""}
    </span>
  );
};

/**
 * Project page "Packages": the one package.json of all functions. Add a package, update one to its latest version or
 * remove it, see which files import each, and fix an import that is not added yet.
 */
export const PackagesSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rules = useFnRules();
  const list = useAddLatestPackage();
  const usage = packageUsage(list.snapshot);
  const missing = [...usage.keys()].filter((name) => !Object.hasOwn(list.packages, name)).sort((a, b) => a.localeCompare(b));
  const names = Object.keys(list.packages).sort((a, b) => a.localeCompare(b));
  const busy = list.isSaving || list.adding !== null;
  const scan = usePackageScan(names.map((name) => ({ name, version: list.packages[name] })));

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.PACKAGES")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.PACKAGES_HINT")}</p>
      <PackageSearch installed={list.packages} onAdd={(name, version) => list.add(name, version)} disabled={busy} />
      {missing.map((name) => (
        <div key={name} className="se-row max-w-md">
          <CircleX size={14} className="se-err" aria-hidden />
          <span className="flex-1">
            <strong className="se-mono">{name}</strong> {t("SETTINGS_TAB.NOT_ADDED")}
          </span>
          <button type="button" className="se-btn" disabled={busy} onClick={() => list.addLatest(name)}>
            {list.adding === name ? <Loader2 size={13} className="animate-spin" aria-hidden /> : <Plus size={13} aria-hidden />}
            <span>{t("SETTINGS_TAB.ADD_PACKAGE_NAME", { name })}</span>
          </button>
        </div>
      ))}
      {list.packages[OLD_SDK_PACKAGE] !== undefined && (
        <div className="se-row max-w-md">
          <CircleX size={14} className="se-err" aria-hidden />
          <span className="flex-1">{t("PACKAGES.OLD_SDK", { old: OLD_SDK_PACKAGE, current: SDK_PACKAGE })}</span>
          <button type="button" className="se-btn" disabled={busy} onClick={() => list.replaceSdk(OLD_SDK_PACKAGE)}>
            {list.adding === OLD_SDK_PACKAGE ? <Loader2 size={13} className="animate-spin" aria-hidden /> : <Replace size={13} aria-hidden />}
            <span>{t("PACKAGES.REPLACE_SDK", { name: SDK_PACKAGE })}</span>
          </button>
        </div>
      )}
      {names.filter((name) => isBlockedModule(name, rules)).map((name) => (
        <div key={name} className="se-row max-w-md">
          <CircleX size={14} className="se-err" aria-hidden />
          <span className="flex-1">{t("PACKAGES.BLOCKED_MODULE", { name })}</span>
        </div>
      ))}
      <div className="flex max-w-2xl flex-col">
        {names.length === 0 && <span className="se-hint">{t("PACKAGES.NONE")}</span>}
        {names.map((name) => {
          const inUse = (usage.get(name) ?? []).length > 0;
          return (
            <div key={name} className="se-pkg-row">
              <code className="se-mono flex-1 truncate">{name}</code>
              <PackageRiskDot name={name} warning={scan.warningOf(name, list.packages[name])} />
              <ImportedBy files={usage.get(name) ?? []} />
              <VersionPicker name={name} installed={list.packages[name]} onPick={(version) => list.setVersion(name, version)} disabled={busy} />
              <button
                type="button"
                className="se-icon-btn"
                aria-label={t("SETTINGS_TAB.UPDATE_PACKAGE", { name })}
                title={t("SETTINGS_TAB.UPDATE_PACKAGE", { name })}
                disabled={busy}
                onClick={() => list.addLatest(name)}
              >
                {list.adding === name ? <Loader2 size={13} className="animate-spin" aria-hidden /> : <ArrowUpCircle size={13} aria-hidden />}
              </button>
              <button
                type="button"
                className="se-icon-btn se-pkg-delete"
                aria-label={t("PACKAGES.REMOVE", { name })}
                title={inUse ? t("PACKAGES.IN_USE") : undefined}
                disabled={busy || inUse}
                onClick={() => list.remove(name)}
              >
                <Trash2 size={13} aria-hidden />
              </button>
            </div>
          );
        })}
      </div>
      <span className="se-hint">{t("SETTINGS_TAB.PACKAGES_SHARED")}</span>
    </div>
  );
};
