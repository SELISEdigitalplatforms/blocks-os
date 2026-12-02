import { useT } from "@seliseblocks/genesis-os";
import { X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { VersionPicker } from "@/modules/logic/function-app/components/packages/version-picker";
import { usePackageInfo } from "@/modules/logic/function-app/hooks/use-packages";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";

/** The package a build finding is about: `where` is `name@version` or the name. */
export const packageOfWhere = (where: string) => {
  const at = where.lastIndexOf("@");
  return at > 0 ? where.slice(0, at) : where;
};

const LicenseCell = ({ name }: { name: string }) => {
  const { data } = usePackageInfo(name);
  return <span className="text-sm text-medium-emphasis">{data?.license ?? "—"}</span>;
};

interface IInstalledCardProps {
  packages: Record<string, string>;
  /** Packages that are not in the base commit's package.json. */
  added: Set<string>;
  usage: Map<string, string[]>;
  problems: IBuildFinding[];
  onVersion: (name: string, version: string) => void;
  onRemove: (name: string) => void;
  isSaving: boolean;
  /** The package whose version list opens at once (from the blocked-package fix). */
  focus: string | null;
}

/** "Installed": one exact-version list for the whole tenant app, who uses each package, and its last checks. */
export const InstalledCard = ({ packages, added, usage, problems, onVersion, onRemove, isSaving, focus }: IInstalledCardProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const names = Object.keys(packages).sort((a, b) => a.localeCompare(b));
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex flex-col gap-1">
          <span className="text-base font-semibold">{t("PACKAGES.INSTALLED", { count: names.length })}</span>
          <span className="text-xs text-medium-emphasis">{t("PACKAGES.INSTALLED_HINT")}</span>
        </div>
        {names.length === 0 ? (
          <p className="py-6 text-center text-sm text-medium-emphasis">{t("PACKAGES.NONE")}</p>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("PACKAGES.PACKAGE")}</TableHead>
                <TableHead>{t("PACKAGES.VERSION")}</TableHead>
                <TableHead>{t("PACKAGES.USED_BY")}</TableHead>
                <TableHead>{t("PACKAGES.LICENSE")}</TableHead>
                <TableHead>{t("PACKAGES.CHECKS")}</TableHead>
                <TableHead>
                  <span className="sr-only">{t("TABLE.ROW_ACTIONS")}</span>
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {names.map((name) => {
                const users = usage.get(name) ?? [];
                const problem = problems.find((item) => packageOfWhere(item.where) === name);
                return (
                  <TableRow key={name}>
                    <TableCell>
                      <span className="flex items-center gap-2">
                        <code className="font-mono text-sm">{name}</code>
                        {added.has(name) && <ChangeMark mark="A" />}
                      </span>
                    </TableCell>
                    <TableCell>
                      <VersionPicker name={name} installed={packages[name]} onPick={(version) => onVersion(name, version)} disabled={isSaving} defaultOpen={focus === name} />
                    </TableCell>
                    <TableCell className="text-sm text-medium-emphasis" title={users.join("\n")}>
                      {users.length === 1 ? users[0] : t("PACKAGES.FILES", { count: users.length })}
                    </TableCell>
                    <TableCell>
                      <LicenseCell name={name} />
                    </TableCell>
                    <TableCell>
                      {problem ? (
                        <span className="text-sm font-medium text-error">{problem.code}</span>
                      ) : (
                        <span className="text-sm text-medium-emphasis">{t("PACKAGES.NO_PROBLEM")}</span>
                      )}
                    </TableCell>
                    <TableCell>
                      <Button
                        variant="ghost"
                        size="icon"
                        className="h-7 w-7"
                        aria-label={t("PACKAGES.REMOVE", { name })}
                        title={users.length ? t("PACKAGES.IN_USE") : undefined}
                        disabled={users.length > 0 || isSaving}
                        onClick={() => onRemove(name)}
                      >
                        <X className="h-3.5 w-3.5" />
                      </Button>
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        )}
        <p className="text-xs text-medium-emphasis">{t("PACKAGES.NO_SCRIPTS")}</p>
      </CardContent>
    </Card>
  );
};
