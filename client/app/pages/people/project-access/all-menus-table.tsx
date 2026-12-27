import { useT } from "@seliseblocks/genesis-os";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import type { IProjectFeature } from "@blocks-identifier/models/project-access.model";
import { hasView, levelOf, type Level } from "./grant-model";
import type { AccessColumn } from "./access-table";
import { I18N_MODULE } from "./access-labels";

export interface MenuGroup {
  id: string;
  label: string;
  features: IProjectFeature[];
}

interface AllMenusTableProps {
  features: IProjectFeature[];
  groups: MenuGroup[];
  columns: AccessColumn[];
  /** `null` group: the whole environment (Full stores `*`). */
  onLevel: (columnKey: string, group: MenuGroup | null, level: Exclude<Level, "custom">) => void;
  /** While a save runs nothing can be changed. */
  disabled?: boolean;
}

/** "All console menus": None, View only, Custom or Full per environment and per group (H3). */
export const AllMenusTable = ({
  features,
  groups,
  columns,
  onLevel,
  disabled = false,
}: AllMenusTableProps) => {
  const { t } = useT(I18N_MODULE);
  const levelText: Record<Level, string> = {
    none: t("PROJECT_ACCESS.LEVEL_NONE"),
    view: t("PROJECT_ACCESS.LEVEL_VIEW_ONLY"),
    custom: t("PROJECT_ACCESS.LEVEL_CUSTOM"),
    full: t("PROJECT_ACCESS.LEVEL_FULL"),
  };

  const rows: Array<{ key: string; title: string; detail: string; group: MenuGroup | null }> = [
    {
      key: "*",
      title: t("PROJECT_ACCESS.ALL_CONSOLE_MENUS"),
      detail: t("PROJECT_ACCESS.THE_WHOLE_ENVIRONMENT"),
      group: null,
    },
    ...groups.map((group) => ({
      key: group.id,
      title: group.label,
      detail: t("PROJECT_ACCESS.MENU_COUNT", { count: group.features.length }),
      group,
    })),
  ];

  return (
    <div className="overflow-x-auto rounded-lg border">
      <table className="w-full border-collapse text-sm">
        <thead className="bg-surface">
          <tr>
            <th
              scope="col"
              className="sticky left-0 z-10 bg-surface px-4 py-3 text-left font-medium"
            >
              {t("PROJECT_ACCESS.MENUS")}
            </th>
            {columns.map((column) => (
              <th
                key={column.key}
                scope="col"
                title={column.full}
                className={cn(
                  "min-w-[8rem] px-2 py-3 text-center font-medium",
                  !column.enabled && "text-low-emphasis",
                )}
              >
                {column.short}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => {
            const scope = row.group ? row.group.features : features;
            const viewPossible = scope.some(hasView);
            return (
              <tr key={row.key} className="border-t">
                <th
                  scope="row"
                  className="sticky left-0 z-10 bg-white px-4 py-2 text-left align-middle font-normal"
                >
                  <span className="block">{row.title}</span>
                  <span className="block text-xs text-medium-emphasis">{row.detail}</span>
                </th>
                {columns.map((column) => {
                  const level = levelOf(column.draft, scope);
                  const changed = level !== levelOf(column.saved, scope);
                  return (
                    <td
                      key={column.key}
                      className={cn("px-2 py-2", changed && column.enabled && "bg-warning-50")}
                    >
                      {column.enabled ? (
                        <Select
                          value={level}
                          disabled={disabled}
                          onValueChange={(value) =>
                            onLevel(column.key, row.group, value as Exclude<Level, "custom">)
                          }
                        >
                          <SelectTrigger
                            className="h-11 min-w-[7rem]"
                            aria-label={t("PROJECT_ACCESS.CELL_LABEL", {
                              action: row.title,
                              column: column.full,
                            })}
                          >
                            <SelectValue />
                          </SelectTrigger>
                          <SelectContent>
                            <SelectItem value="none">{levelText.none}</SelectItem>
                            <SelectItem value="view" disabled={!viewPossible}>
                              {levelText.view}
                            </SelectItem>
                            {/* Shown for a mixed state; it cannot be chosen. */}
                            <SelectItem value="custom" disabled>
                              {levelText.custom}
                            </SelectItem>
                            <SelectItem value="full">{levelText.full}</SelectItem>
                          </SelectContent>
                        </Select>
                      ) : (
                        <span className="block text-center text-xs text-low-emphasis">
                          {t("PROJECT_ACCESS.NOT_ADDED")}
                        </span>
                      )}
                    </td>
                  );
                })}
              </tr>
            );
          })}
        </tbody>
      </table>
      <p className="border-t px-4 py-2 text-xs text-medium-emphasis">
        {t("PROJECT_ACCESS.FULL_COVERS_LATER_MENUS")}
      </p>
    </div>
  );
};
