import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  PERMISSION_PREFIX,
  takesPackage,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import { TogglePill } from "@/modules/logic/function-app/components/project-transfer/review-file-card";
import type {
  IImportPreview,
  IReviewChoices,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const KIND_TAG: Record<string, string> = {
  add: "bg-emerald-50 text-success",
  update: "bg-warning-50 text-warning-800",
  older: "bg-red-50 text-red-700",
};

const Card = ({
  title,
  count,
  children,
}: Readonly<{ title: string; count: string; children: ReactNode }>) => (
  <section className="overflow-hidden rounded-md border bg-background">
    <header className="flex items-center gap-2 border-b bg-muted/40 px-3 py-2 text-xs">
      <span className="font-semibold">{title}</span>
      <span className="rounded-full bg-muted px-2 py-px text-[11px] font-semibold">{count}</span>
    </header>
    <ul className="divide-y text-xs">{children}</ul>
  </section>
);

/** Who can call, in plain words. */
export const useAccessText = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (label: string | null) => {
    if (!label) return t("TRANSFER.ACCESS_SIGNED_IN");
    if (label.startsWith(PERMISSION_PREFIX))
      return t("TRANSFER.ACCESS_PERMISSION", { name: label.slice(PERMISSION_PREFIX.length) });
    if (label === "public") return t("TRANSFER.ACCESS_PUBLIC");
    if (label === "rules") return t("TRANSFER.ACCESS_RULES");
    return t("TRANSFER.ACCESS_SIGNED_IN");
  };
};

export const PackagesPanel = ({
  preview,
  choices,
  onTake,
}: Readonly<{
  preview: IImportPreview;
  choices: IReviewChoices;
  onTake: (name: string, take: boolean) => void;
}>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (preview.packages.length === 0)
    return <p className="text-sm text-medium-emphasis">{t("TRANSFER.NO_PACKAGES")}</p>;
  return (
    <Card title={t("TRANSFER.TAB_PACKAGES")} count={String(preview.packages.length)}>
      {preview.packages.map((pkg) => {
        const take = takesPackage(pkg, choices);
        return (
          <li key={pkg.name} className="flex flex-wrap items-center gap-3 px-3 py-2">
            <span
              className={cn(
                "rounded-full px-2 py-px text-[11px] font-semibold",
                KIND_TAG[pkg.kind],
              )}
            >
              {t(`TRANSFER.PACKAGE_${pkg.kind.toUpperCase()}`)}
            </span>
            <span className="font-mono">{pkg.name}</span>
            <span className="font-mono text-medium-emphasis">{`${pkg.here ?? "—"} → ${pkg.incoming}`}</span>
            {pkg.kind === "older" && !take && (
              <span className="text-warning-800">
                {t("TRANSFER.KEPT_NEWER", { version: pkg.here ?? "" })}
              </span>
            )}
            <span className="ml-auto">
              <TogglePill
                label={
                  pkg.kind === "older"
                    ? t("TRANSFER.USE_INCOMING", { version: pkg.incoming })
                    : t("TRANSFER.INCLUDE")
                }
                on={take}
                onChange={(on) => onTake(pkg.name, on)}
              />
            </span>
          </li>
        );
      })}
    </Card>
  );
};

export const SettingsPanel = ({ preview }: Readonly<{ preview: IImportPreview }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const accessText = useAccessText();
  if (preview.settings.length === 0)
    return <p className="text-sm text-medium-emphasis">{t("TRANSFER.NO_SETTINGS")}</p>;
  return (
    <Card title={t("TRANSFER.TAB_SETTINGS")} count={String(preview.settings.length)}>
      {preview.settings.map((entry) => (
        <li key={entry.functionId} className="flex flex-wrap items-center gap-3 px-3 py-2">
          <span className="font-mono font-semibold">{entry.functionId}</span>
          {entry.isNew && (
            <span className="rounded-full bg-emerald-50 px-2 py-px text-[11px] font-semibold text-success">
              {t("TRANSFER.STATUS_NEW")}
            </span>
          )}
          {entry.changes
            .filter((change) => change !== "access")
            .map((change) => (
              <span key={change} className="text-medium-emphasis">
                {t(`TRANSFER.CHANGE_${change.toUpperCase()}`)}
              </span>
            ))}
          {(entry.changes.includes("access") || entry.isNew) && (
            <span>
              <span>{t("TRANSFER.WHO_CAN_CALL")} </span>
              {!entry.isNew && (
                <span className="text-error line-through">{accessText(entry.accessBefore)}</span>
              )}
              {!entry.isNew && <span> → </span>}
              <span className="text-success">{accessText(entry.accessAfter)}</span>
            </span>
          )}
          {entry.newPermission && (
            <span className="text-medium-emphasis">
              {t("TRANSFER.NEW_PERMISSION", { name: entry.newPermission })}
            </span>
          )}
          {entry.accessLooser && (
            <span className="ml-auto rounded-full bg-red-600 px-2 py-px text-[11px] font-semibold text-white">
              {t("TRANSFER.CHECK")}
            </span>
          )}
        </li>
      ))}
    </Card>
  );
};

export const NamesPanel = ({ preview }: Readonly<{ preview: IImportPreview }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (preview.names.length === 0)
    return <p className="text-sm text-medium-emphasis">{t("TRANSFER.NO_NAMES")}</p>;
  const missing = preview.names.filter((name) => name.missing).length;
  return (
    <Card title={t("TRANSFER.TAB_NAMES")} count={t("TRANSFER.MISSING_COUNT", { count: missing })}>
      {preview.names.map((name) => (
        <li
          key={`${name.kind}:${name.name}`}
          className="flex flex-wrap items-center gap-3 px-3 py-2"
        >
          <span className="font-mono">{name.name}</span>
          <span className="rounded-full bg-muted px-2 py-px text-[11px] font-semibold">
            {t(name.kind === "secret" ? "TRANSFER.KIND_SECRET" : "TRANSFER.KIND_CONFIG")}
          </span>
          <span className="text-medium-emphasis">
            {name.missing ? t("TRANSFER.NO_VALUE_HERE") : t("TRANSFER.HAS_VALUE")}
          </span>
          {name.missing && <span className="ml-auto text-primary">{t("TRANSFER.SET_AFTER")}</span>}
        </li>
      ))}
    </Card>
  );
};
