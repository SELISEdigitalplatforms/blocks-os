import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ChevronDown, Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { usePackageVersions } from "@/modules/logic/function-app/hooks/use-packages";
import { usePackageScan } from "@/modules/logic/function-app/hooks/use-package-scan";
import { PackageRiskNote } from "@/modules/logic/function-app/components/packages/package-risk-note";
import { isBlocked } from "@/modules/logic/function-app/utils/package-risk";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { isPrerelease, majorOf } from "@/modules/logic/function-app/utils/package-json";

const SHOWN = 15;

interface IVersionPickerProps {
  name: string;
  installed: string;
  onPick: (version: string) => void;
  disabled?: boolean;
  /** Opens the list at once (the "change version" fix of a blocked package). */
  defaultOpen?: boolean;
}

/** Exact versions of one package, newest first, with latest / installed / pre-release tags and a breaking warning. */
export const VersionPicker = ({
  name,
  installed,
  onPick,
  disabled,
  defaultOpen = false,
}: Readonly<IVersionPickerProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(defaultOpen);
  const { data, isLoading, isError, error } = usePackageVersions(open ? name : null);
  const versions = [...(data?.versions ?? [])].reverse().slice(0, SHOWN);
  const installedMajor = majorOf(installed);
  const scan = usePackageScan(
    versions.map((version) => ({ name, version })),
    { enabled: open },
  );
  const pick = (version: string) => {
    setOpen(false);
    if (version !== installed) onPick(version);
  };
  const breaking = versions.find(
    (version) =>
      !isPrerelease(version) && installedMajor !== null && (majorOf(version) ?? 0) > installedMajor,
  );

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button
          variant="outline"
          size="sm"
          className="h-8 gap-1.5 font-mono text-xs"
          disabled={disabled}
          aria-label={t("PACKAGES.CHANGE_VERSION", { name })}
        >
          {installed}
          <ChevronDown className="h-3 w-3" />
        </Button>
      </PopoverTrigger>
      <PopoverContent className="w-72 p-2" align="start">
        {isLoading && (
          <p className="flex items-center gap-2 p-2 text-xs text-medium-emphasis">
            <Loader2 className="h-3.5 w-3.5 animate-spin" />
            {t("PACKAGES.LOADING_VERSIONS")}
          </p>
        )}
        {isError && (
          <p className="p-2 text-xs text-error">
            {errorInfo(error).message ?? t("PACKAGES.VERSIONS_FAILED")}
          </p>
        )}
        <ul
          className="flex max-h-72 flex-col overflow-y-auto"
          aria-label={t("PACKAGES.VERSIONS", { name })}
        >
          {versions.map((version) => {
            const warning = scan.warningOf(name, version);
            return (
              <li key={version}>
                <button
                  type="button"
                  className={cn(
                    "flex w-full items-center justify-between rounded-sm px-2 py-1.5 text-left font-mono text-xs hover:bg-muted disabled:opacity-60",
                    version === installed && "bg-blocks-primary-25",
                  )}
                  disabled={isBlocked(warning) && version !== installed}
                  onClick={() => pick(version)}
                >
                  <span>{version}</span>
                  <span className="font-sans text-[11px] text-medium-emphasis">
                    {[
                      version === data?.latest ? t("PACKAGES.LATEST") : "",
                      version === installed ? t("PACKAGES.INSTALLED_TAG") : "",
                      isPrerelease(version) ? t("PACKAGES.PRERELEASE") : "",
                    ]
                      .filter(Boolean)
                      .join(" · ")}
                  </span>
                </button>
                <div className="px-2">
                  <PackageRiskNote warning={warning} onUse={pick} />
                </div>
              </li>
            );
          })}
        </ul>
        {breaking && (
          <p className="mt-2 rounded-sm bg-warning-50 p-2 text-xs text-warning-800">
            {t("PACKAGES.BREAKING", { major: majorOf(breaking) ?? "" })}
          </p>
        )}
      </PopoverContent>
    </Popover>
  );
};
