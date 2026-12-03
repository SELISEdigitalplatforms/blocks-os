import { useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import type { ILanguageConfig } from "@/modules/localization/models/language";
import { ExportSelectionStep, type ExportScope } from "./export-selection-step";

const MODULE = "localization.tools";

export interface ExportLanguageStepProps {
  languages: ILanguageConfig[] | undefined;
  isLoading: boolean;
  isError: boolean;
  onRetry: () => void;
  scope: ExportScope;
  onScopeChange: (scope: ExportScope) => void;
  selected: ReadonlySet<string>;
  onSelectedChange: (selected: Set<string>) => void;
}

/** Step 2: all languages, or a selection shown as "{name} ({code})" with the default language marked. */
export function ExportLanguageStep({
  languages,
  isLoading,
  isError,
  onRetry,
  scope,
  onScopeChange,
  selected,
  onSelectedChange,
}: Readonly<ExportLanguageStepProps>) {
  const { t } = useT(MODULE);

  const items = useMemo(
    () =>
      languages?.map((language) => {
        const defaultMark = language.isDefault ? ` ${t("EXPORT_KEY.DEFAULT_LANGUAGE_MARK")}` : "";
        return {
          id: language.languageCode,
          label: `${language.languageName} (${language.languageCode})${defaultMark}`,
        };
      }),
    [languages, t],
  );

  return (
    <ExportSelectionStep
      idPrefix="export-language"
      scope={scope}
      onScopeChange={onScopeChange}
      allLabel={t("EXPORT_KEY.ALL_LANGUAGES")}
      selectedLabel={t("EXPORT_KEY.SELECTED_LANGUAGES")}
      items={items}
      isLoading={isLoading}
      isError={isError}
      onRetry={onRetry}
      loadFailedText={t("EXPORT_KEY.LANGUAGES_LOAD_FAILED")}
      emptyText={t("EXPORT_KEY.NO_LANGUAGES_FOUND")}
      selected={selected}
      onSelectedChange={onSelectedChange}
    />
  );
}
