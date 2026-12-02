import { useMemo, useState } from "react";
import { Plus, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { useWorkbenchMenuStyle } from "@/modules/logic/function-app/components/workbench/parts/use-menu-style";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

export interface IPickerOption {
  /** What the file stores (role slug, permission key, action name). */
  value: string;
  /** What the chip and the menu show. */
  label: string;
}

export interface IChipPickerProps {
  label: string;
  addLabel: string;
  values: readonly string[];
  options: readonly IPickerOption[];
  onChange: (values: string[]) => void;
  /** Typed text that matches no option can be added as it is. */
  allowCustom?: boolean;
  /** Marks a chip whose value is not in the loaded options as "Not found". */
  markMissing?: boolean;
  isLoading?: boolean;
  isError?: boolean;
  disabled?: boolean;
  max?: number;
  maxChars?: number;
}

interface IChipProps {
  value: string;
  label: string;
  missing: boolean;
  onRemove: () => void;
}

const Chip = ({ value, label, missing, onRemove }: Readonly<IChipProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="se-tag" data-missing={missing} title={value}>
      <span>{label}</span>
      {missing && <span className="se-pill se-warn">{t("PICKER.NOT_FOUND")}</span>}
      <button
        type="button"
        className="se-link"
        aria-label={t("TRIGGER.REMOVE", { name: label })}
        onClick={onRemove}
      >
        <X size={11} aria-hidden />
      </button>
    </span>
  );
};

interface IMenuProps {
  label: string;
  choices: readonly IPickerOption[];
  custom: string | null;
  query: string;
  setQuery: (query: string) => void;
  onPick: (value: string) => void;
  isLoading?: boolean;
  isError?: boolean;
  placeholder: string;
}

const statusLine = (
  isLoading: boolean | undefined,
  isError: boolean | undefined,
  empty: boolean,
  t: (key: string) => string,
) => {
  if (isLoading) return t("SETTINGS_TAB.LOADING");
  if (isError) return t("PICKER.LOAD_FAILED");
  return empty ? t("PICKER.NONE") : null;
};

/** The search box and the list of choices inside the open menu. */
const PickerMenu = ({
  label,
  choices,
  custom,
  query,
  setQuery,
  onPick,
  isLoading,
  isError,
  placeholder,
}: Readonly<IMenuProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const first = custom ?? choices[0]?.value;
  const status = statusLine(isLoading, isError, choices.length === 0 && !custom, t);
  return (
    <>
      <input
        className="se-input w-full"
        aria-label={placeholder}
        placeholder={placeholder}
        value={query}
        onChange={(event) => setQuery(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter" && first) {
            event.preventDefault();
            onPick(first);
          }
        }}
      />
      <div role="menu" aria-label={label} className="mt-1 max-h-60 overflow-y-auto">
        {choices.map((choice) => (
          <button
            key={choice.value}
            type="button"
            role="menuitem"
            onClick={() => onPick(choice.value)}
          >
            <span>{choice.label}</span>
            {choice.label !== choice.value && (
              <span className="se-hint se-mono">{choice.value}</span>
            )}
          </button>
        ))}
        {custom && (
          <button type="button" role="menuitem" onClick={() => onPick(custom)}>
            {t("PICKER.USE", { value: custom })}
          </button>
        )}
      </div>
      {status && <p className="se-hint px-2 py-1">{status}</p>}
    </>
  );
};

const matches = (option: IPickerOption, text: string) =>
  option.label.toLowerCase().includes(text) || option.value.toLowerCase().includes(text);

/**
 * Names as chips with a "+ Add …" menu (workbench menu look) that lists the loaded options with a search box. With
 * `allowCustom`, typed text that matches nothing can be added too; without it only listed options can be picked.
 */
export const ChipPicker = (props: Readonly<IChipPickerProps>) => {
  const {
    label,
    addLabel,
    values,
    options,
    onChange,
    allowCustom,
    markMissing,
    isLoading,
    isError,
    disabled,
    max = 50,
    maxChars = 128,
  } = props;
  const { t } = useT(FUNCTION_APP_MODULE);
  const menu = useWorkbenchMenuStyle();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const labelOf = useMemo(
    () => new Map(options.map((option) => [option.value, option.label])),
    [options],
  );
  const text = query.trim();
  const choices = options.filter(
    (option) => !values.includes(option.value) && matches(option, text.toLowerCase()),
  );
  const isNew =
    text.length > 0 && text.length <= maxChars && !values.includes(text) && !labelOf.has(text);
  const custom = allowCustom && isNew ? text : null;
  const canCheckMissing = markMissing && !isLoading && !isError;

  const pick = (value: string) => {
    if (!values.includes(value) && values.length < max) onChange([...values, value]);
    setQuery("");
    setOpen(false);
  };

  return (
    <fieldset className="se-tag-input m-0 min-w-0" aria-label={label}>
      {values.map((value) => (
        <Chip
          key={value}
          value={value}
          label={labelOf.get(value) ?? value}
          missing={!!canCheckMissing && !labelOf.has(value)}
          onRemove={() => onChange(values.filter((item) => item !== value))}
        />
      ))}
      {values.length < max && (
        <Popover open={open} onOpenChange={setOpen}>
          <PopoverTrigger asChild>
            <button type="button" className="se-link se-row" disabled={disabled}>
              <Plus size={12} aria-hidden />
              <span>{addLabel}</span>
            </button>
          </PopoverTrigger>
          <PopoverContent align="start" className={`${menu.className} w-72 p-1`} style={menu.style}>
            <PickerMenu
              label={label}
              choices={choices}
              custom={custom}
              query={query}
              setQuery={setQuery}
              onPick={pick}
              isLoading={isLoading}
              isError={isError}
              placeholder={allowCustom ? t("PICKER.SEARCH_OR_TYPE") : t("PICKER.SEARCH")}
            />
          </PopoverContent>
        </Popover>
      )}
    </fieldset>
  );
};
