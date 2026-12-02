import { useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useGetLanguageModule } from "@/modules/localization/hooks/use-language-manager";
import { ExportSelectionStep, type ExportScope } from "./export-selection-step";

const MODULE = "localization.tools";

export interface ExportModuleStepProps {
  projectKey: string;
  scope: ExportScope;
  onScopeChange: (scope: ExportScope) => void;
  selected: ReadonlySet<string>;
  onSelectedChange: (selected: Set<string>) => void;
}

/** Step 1: all modules, or a searchable selection. The module list is requested only once "Selected" is chosen. */
export function ExportModuleStep({
  projectKey,
  scope,
  onScopeChange,
  selected,
  onSelectedChange,
}: Readonly<ExportModuleStepProps>) {
  const { t } = useT(MODULE);
  const { data, isPending, isError, refetch } = useGetLanguageModule(projectKey, {
    enabled: scope === "selected",
  });

  const items = useMemo(
    () =>
      data
        ?.map((module) => ({ id: module.itemId, label: module.moduleName }))
        .sort((a, b) => a.label.localeCompare(b.label)),
    [data],
  );

  return (
    <ExportSelectionStep
      idPrefix="export-module"
      scope={scope}
      onScopeChange={onScopeChange}
      allLabel={t("EXPORT_KEY.ALL_MODULES")}
      selectedLabel={t("EXPORT_KEY.SELECTED_MODULES")}
      items={items}
      isLoading={isPending}
      isError={isError}
      onRetry={() => void refetch()}
      loadFailedText={t("EXPORT_KEY.MODULES_LOAD_FAILED")}
      emptyText={t("EXPORT_KEY.NO_MODULES")}
      noMatchText={(query) => t("EXPORT_KEY.NO_MODULES_MATCH", { query })}
      searchPlaceholder={t("EXPORT_KEY.SEARCH_MODULES")}
      selected={selected}
      onSelectedChange={onSelectedChange}
    />
  );
}
