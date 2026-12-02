import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { AlertTriangle, CheckCircle2 } from "lucide-react";
import { Table, TableBody, TableCell, TableRow } from "@/components/ui-kits/table/table";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IMigrationReport } from "@/modules/logic/function-app/types/function-app.types";
import { withCode } from "@/modules/logic/function-app/utils/rich";

const TS_NOCHECK = "@ts-nocheck";

const Section = ({ title, children }: Readonly<{ title: string; children: ReactNode }>) => (
  <section className="flex flex-col gap-2">
    <h3 className="text-sm font-semibold">{title}</h3>
    {children}
  </section>
);

const FilesSection = ({ report }: Readonly<{ report: IMigrationReport }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (report.functions.length === 0) return <p className="text-xs text-medium-emphasis">{t("MIGRATE.NO_FUNCTIONS")}</p>;
  return (
    <>
      <div className="rounded-md border">
        <Table>
          <TableBody>
            {report.functions.map((fn) => {
              const noCheck = fn.warnings.some((warning) => warning.includes(TS_NOCHECK));
              const others = fn.warnings.filter((warning) => !warning.includes(TS_NOCHECK));
              return (
                <TableRow key={fn.oldId}>
                  <TableCell className="font-mono text-xs">{fn.name}</TableCell>
                  <TableCell className="font-mono text-xs font-semibold">{fn.file}</TableCell>
                  <TableCell className="text-xs">
                    {noCheck || others.length > 0 ? (
                      <span className="flex items-center gap-1.5 text-warning-800">
                        <AlertTriangle className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
                        <span>{noCheck ? withCode(t("MIGRATE.NOCHECK_ADDED")) : others[0]}</span>
                      </span>
                    ) : (
                      <span className="flex items-center gap-1.5 text-success">
                        <CheckCircle2 className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
                        <span>{t("MIGRATE.CONVERTED_OK")}</span>
                      </span>
                    )}
                  </TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
      </div>
      <p className="text-xs text-medium-emphasis">{withCode(t("MIGRATE.TS_ONLY"))}</p>
    </>
  );
};

const PackagesSection = ({ report }: Readonly<{ report: IMigrationReport }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const count = Object.keys(report.packages).length;
  return (
    <div className="rounded-md border">
      <Table>
        <TableBody>
          <TableRow>
            <TableCell className="text-xs font-semibold">{t("OS_PAGES.PACKAGES_COUNT", { count })}</TableCell>
            <TableCell className="text-xs text-medium-emphasis">{t("OS_PAGES.PACKAGES_MERGED")}</TableCell>
          </TableRow>
          {report.conflicts.map((conflict) => (
            <TableRow key={conflict.package}>
              <TableCell className="font-mono text-xs font-semibold">{conflict.package}</TableCell>
              <TableCell className="text-xs text-warning-800">
                {t("OS_PAGES.PACKAGE_CONFLICT", { versions: conflict.versions.join(` ${t("OS_PAGES.AND")} `), chosen: conflict.chosen })}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </div>
  );
};

/** What the dry run found: files, merged packages (with version conflicts) and warnings. Nothing is written yet. */
export const MigrateReport = ({ report }: Readonly<{ report: IMigrationReport }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex max-h-[60vh] flex-col gap-5 overflow-y-auto pr-1">
      <Section title={t("MIGRATE.CONVERTED", { count: report.functions.length })}>
        <FilesSection report={report} />
      </Section>
      {Object.keys(report.packages).length > 0 && (
        <Section title={t("MIGRATE.PACKAGES")}>
          <PackagesSection report={report} />
        </Section>
      )}
      {report.warnings.length > 0 && (
        <Section title={t("MIGRATE.FOUND")}>
          <ul className="flex flex-col gap-1.5 rounded-md border border-warning-200 bg-warning-50 px-3 py-2 text-xs text-warning-800">
            {report.warnings.map((warning) => (
              <li key={warning} className="flex items-start gap-1.5">
                <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden="true" />
                <span>{warning}</span>
              </li>
            ))}
          </ul>
        </Section>
      )}
    </div>
  );
};
