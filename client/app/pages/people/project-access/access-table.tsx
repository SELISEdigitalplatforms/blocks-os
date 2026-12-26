import { AlertTriangle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { cn } from "@/lib/utils";
import type { IProjectFeature } from "@blocks-identifier/models/project-access.model";
import { grantOf, VIEW, type EnvDraft } from "./grant-model";
import { I18N_MODULE } from "./access-labels";

/** One column of the table: an environment, or the whole project for a project menu. */
/** A checkbox state for "All actions": ticked, partly ticked or empty. */
const checkedState = (all: boolean, held: number): boolean | "indeterminate" => {
  if (all) return true;
  return held > 0 ? "indeterminate" : false;
};

export interface AccessColumn {
  key: string;
  short: string;
  full: string;
  /** False for an environment the person is not in: shown disabled and never sent (C2). */
  enabled: boolean;
  saved: EnvDraft;
  draft: EnvDraft;
}

interface AccessTableProps {
  feature: IProjectFeature;
  columns: AccessColumn[];
  operationLabel: (operationId: string) => string;
  operationWarning: (operationId: string) => string | null;
  onToggle: (columnKey: string, operationId: string, checked: boolean) => void;
  onToggleAll: (columnKey: string, checked: boolean) => void;
  /** While a save runs nothing can be changed, so no edit is lost when it returns. */
  disabled?: boolean;
}

const holds = (draft: EnvDraft, grant: string) => draft.full || draft.grants.has(grant);

/**
 * The picked menu: its actions as rows, the environments as columns, with an "All actions" row
 * first. Only this table is rendered, whatever the number of menus (§5).
 */
export const AccessTable = ({
  feature,
  columns,
  operationLabel,
  operationWarning,
  onToggle,
  onToggleAll,
  disabled = false,
}: AccessTableProps) => {
  const { t } = useT(I18N_MODULE);
  const hasView = feature.operations.some((op) => op.id === VIEW);

  return (
    <div className="overflow-x-auto rounded-lg border">
      <table className="w-full border-collapse text-sm">
        <thead className="bg-surface">
          <tr>
            <th
              scope="col"
              className="sticky left-0 z-10 bg-surface px-4 py-3 text-left font-medium"
            >
              {t("PROJECT_ACCESS.ACTION")}
            </th>
            {columns.map((column) => (
              <th
                key={column.key}
                scope="col"
                title={column.full}
                className={cn(
                  "min-w-[4.5rem] px-3 py-3 text-center font-medium",
                  !column.enabled && "text-low-emphasis",
                )}
              >
                <span className="block">{column.short}</span>
                {!column.enabled && (
                  <span className="block text-xs font-normal">{t("PROJECT_ACCESS.NOT_ADDED")}</span>
                )}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          <tr className="border-t">
            <th scope="row" className="sticky left-0 z-10 bg-white px-4 py-3 text-left font-normal">
              {t("PROJECT_ACCESS.ALL_ACTIONS")}
            </th>
            {columns.map((column) => {
              const held = feature.operations.filter((op) =>
                holds(column.draft, grantOf(feature.id, op.id)),
              ).length;
              const all = held === feature.operations.length && held > 0;
              return (
                <td key={column.key} className="px-3 py-3 text-center">
                  <Checkbox
                    className="h-5 w-5"
                    checked={checkedState(all, held)}
                    disabled={!column.enabled || disabled}
                    aria-label={t("PROJECT_ACCESS.CELL_LABEL", {
                      action: t("PROJECT_ACCESS.ALL_ACTIONS"),
                      column: column.full,
                    })}
                    onCheckedChange={() => onToggleAll(column.key, !all)}
                  />
                </td>
              );
            })}
          </tr>
          {feature.operations.map((op) => {
            const grant = grantOf(feature.id, op.id);
            const warning = operationWarning(op.id);
            const label = operationLabel(op.id);
            return (
              <tr key={op.id} className="border-t">
                <th
                  scope="row"
                  className="sticky left-0 z-10 bg-white px-4 py-3 text-left align-top font-normal"
                >
                  <span className="block">{label}</span>
                  {warning && (
                    <span className="mt-0.5 flex items-center gap-1.5 text-xs text-warning-700">
                      <AlertTriangle className="h-3 w-3 shrink-0" aria-hidden />
                      {warning}
                    </span>
                  )}
                </th>
                {columns.map((column) => {
                  const checked = holds(column.draft, grant);
                  const changed = checked !== holds(column.saved, grant);
                  // View stays ticked while another action of the menu is ticked (C4).
                  const locked =
                    op.id === VIEW &&
                    feature.operations.some(
                      (other) =>
                        other.id !== VIEW && holds(column.draft, grantOf(feature.id, other.id)),
                    );
                  return (
                    <td
                      key={column.key}
                      className={cn(
                        "px-3 py-3 text-center",
                        changed && column.enabled && "bg-warning-50",
                      )}
                    >
                      <Checkbox
                        className="h-5 w-5"
                        checked={checked}
                        disabled={!column.enabled || locked || disabled}
                        aria-label={t("PROJECT_ACCESS.CELL_LABEL", {
                          action: label,
                          column: column.full,
                        })}
                        onCheckedChange={(value) => onToggle(column.key, op.id, value === true)}
                      />
                      {changed && column.enabled && (
                        <span className="sr-only">{t("PROJECT_ACCESS.CHANGED")}</span>
                      )}
                    </td>
                  );
                })}
              </tr>
            );
          })}
        </tbody>
      </table>
      {hasView && feature.operations.length > 1 && (
        <p className="border-t px-4 py-2 text-xs text-medium-emphasis">
          {t("PROJECT_ACCESS.VIEW_IS_INCLUDED")}
        </p>
      )}
    </div>
  );
};
