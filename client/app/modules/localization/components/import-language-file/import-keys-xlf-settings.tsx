import { useEffect, useId, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import type { ILanguageConfig, IModuleGets } from "@/modules/localization/models/language";
import { IMPORT_FIELD_FOCUS_CLASS } from "./import-keys-review-step";
import { XLF_MODULE_NAME_MAX_LENGTH, XLF_NEW_MODULE } from "./xlf-import";

const MODULE = "localization.tools";

/** What the user chose for an `.xlf` (spec #416 §4): a language code and a module id or a new name. */
export interface XlfSettingsValue {
  language: string | null;
  /** A module id, or `XLF_NEW_MODULE` for a new module. */
  module: string | null;
  newModuleName: string;
}

/** An inline error of one XLF field: the server's refusal of the preview, already in words. */
export interface XlfFieldErrors {
  language?: string;
  module?: string;
}

export const EMPTY_XLF_SETTINGS: XlfSettingsValue = {
  language: null,
  module: null,
  newModuleName: "",
};

/** The New module name is too long (a blank one only keeps Continue disabled). */
export const isXlfModuleNameTooLong = (name: string) =>
  name.trim().length > XLF_MODULE_NAME_MAX_LENGTH;

type Props = {
  value: XlfSettingsValue;
  onChange: (value: XlfSettingsValue) => void;
  languages: readonly ILanguageConfig[];
  modules: readonly IModuleGets[];
  errors: XlfFieldErrors;
  disabled: boolean;
};

/**
 * The XLF settings under the chosen `.xlf` (spec #416 §4): the file's language, pre-filled by
 * detection, and the module every key goes to, an existing one or a new one by name. Announced as a
 * group; focus moves to Language when the block appears.
 */
export const ImportKeysXlfSettings = ({
  value,
  onChange,
  languages,
  modules,
  errors,
  disabled,
}: Props) => {
  const { t } = useT(MODULE);
  const id = useId();
  const languageRef = useRef<HTMLButtonElement>(null);
  const headingId = `${id}-heading`;
  const languageId = `${id}-language`;
  const languageHelpId = `${id}-language-help`;
  const languageErrorId = `${id}-language-error`;
  const moduleId = `${id}-module`;
  const moduleErrorId = `${id}-module-error`;
  const nameId = `${id}-name`;
  const nameErrorId = `${id}-name-error`;
  const isNewModule = value.module === XLF_NEW_MODULE;
  const nameTooLong = isNewModule && isXlfModuleNameTooLong(value.newModuleName);

  useEffect(() => {
    languageRef.current?.focus();
  }, []);

  return (
    <div
      role="group"
      aria-labelledby={headingId}
      className="flex flex-col gap-3 rounded-md border border-border bg-card p-3"
      data-testid="import-xlf-settings"
    >
      <p id={headingId} className="text-sm font-semibold text-high-emphasis">
        {t("IMPORT_KEYS_DIALOG.XLF_SETTINGS")}
      </p>

      <div className="flex flex-col gap-1.5">
        <Label htmlFor={languageId} className="text-sm text-high-emphasis">
          {t("IMPORT_KEYS_DIALOG.XLF_LANGUAGE")}
        </Label>
        <Select
          value={value.language ?? ""}
          onValueChange={(language) => onChange({ ...value, language })}
          disabled={disabled}
        >
          <SelectTrigger
            ref={languageRef}
            id={languageId}
            className={cn("h-9 w-full", IMPORT_FIELD_FOCUS_CLASS)}
            aria-invalid={!!errors.language}
            aria-describedby={cn(languageHelpId, errors.language && languageErrorId)}
            data-testid="import-xlf-language"
          >
            <SelectValue placeholder={t("IMPORT_KEYS_DIALOG.XLF_LANGUAGE_PLACEHOLDER")} />
          </SelectTrigger>
          <SelectContent>
            {languages.map((language) => (
              <SelectItem key={language.languageCode} value={language.languageCode}>
                {t("IMPORT_KEYS_DIALOG.XLF_LANGUAGE_OPTION", {
                  name: language.languageName,
                  code: language.languageCode,
                })}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <p id={languageHelpId} className="text-xs text-medium-emphasis">
          {t("IMPORT_KEYS_DIALOG.XLF_LANGUAGE_HELP")}
        </p>
        {errors.language && (
          <p
            id={languageErrorId}
            role="alert"
            className="text-xs text-error"
            data-testid="import-xlf-language-error"
          >
            {errors.language}
          </p>
        )}
      </div>

      <div className="flex flex-col gap-1.5">
        <Label htmlFor={moduleId} className="text-sm text-high-emphasis">
          {t("IMPORT_KEYS_DIALOG.XLF_MODULE")}
        </Label>
        <Select
          value={value.module ?? ""}
          onValueChange={(module) => onChange({ ...value, module })}
          disabled={disabled}
        >
          <SelectTrigger
            id={moduleId}
            className={cn("h-9 w-full", IMPORT_FIELD_FOCUS_CLASS)}
            aria-invalid={!!errors.module}
            aria-describedby={errors.module ? moduleErrorId : undefined}
            data-testid="import-xlf-module"
          >
            <SelectValue placeholder={t("IMPORT_KEYS_DIALOG.XLF_MODULE_PLACEHOLDER")} />
          </SelectTrigger>
          <SelectContent>
            {modules.map((module) => (
              <SelectItem key={module.itemId} value={module.itemId}>
                {module.moduleName}
              </SelectItem>
            ))}
            <SelectItem value={XLF_NEW_MODULE}>{t("IMPORT_KEYS_DIALOG.XLF_NEW_MODULE")}</SelectItem>
          </SelectContent>
        </Select>
        {errors.module && (
          <p
            id={moduleErrorId}
            role="alert"
            className="text-xs text-error"
            data-testid="import-xlf-module-error"
          >
            {errors.module}
          </p>
        )}
      </div>

      {isNewModule && (
        <div className="flex flex-col gap-1.5">
          <Label htmlFor={nameId} className="text-sm text-high-emphasis">
            {t("IMPORT_KEYS_DIALOG.XLF_MODULE_NAME")}
          </Label>
          <Input
            id={nameId}
            value={value.newModuleName}
            onChange={(event) => onChange({ ...value, newModuleName: event.target.value })}
            placeholder={t("IMPORT_KEYS_DIALOG.XLF_MODULE_NAME_PLACEHOLDER")}
            disabled={disabled}
            aria-invalid={nameTooLong}
            aria-describedby={nameTooLong ? nameErrorId : undefined}
            data-testid="import-xlf-module-name"
          />
          {nameTooLong && (
            <p
              id={nameErrorId}
              role="alert"
              className="text-xs text-error"
              data-testid="import-xlf-module-name-error"
            >
              {t("IMPORT_KEYS_DIALOG.XLF_MODULE_NAME_TOO_LONG", {
                count: XLF_MODULE_NAME_MAX_LENGTH,
              })}
            </p>
          )}
        </div>
      )}
    </div>
  );
};
