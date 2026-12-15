import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { X } from "lucide-react";
import { createContext, useCallback, useContext, useId, useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
interface ChipsContextProps {
  value: string[];
  inputValue: string;
  error: string | null;
  errorId: string;
  handleInputChange: (value: string) => void;
  handleKeyDown: (e: React.KeyboardEvent<HTMLInputElement>) => void;
  handleRemoveChip: (item: string) => void;
}
export const ChipsContext = createContext<ChipsContextProps | null>(null);
export const useChipsContext = () => {
  const ctx = useContext(ChipsContext);
  if (!ctx) throw new Error("ChipsInput components must be used within <ChipsInput>");
  return ctx;
};
export const ChipsInputList = () => {
  const { value, handleRemoveChip } = useChipsContext();
  const { t } = useT("os.shared");
  return (
    <>
      {value.map((item, index) => (
        <div
          key={`${item}-${index}`}
          className="flex h-fit items-center gap-2 rounded-sm border bg-muted px-2 py-0.5 text-sm"
        >
          <span className="break-all">{item}</span>
          <button
            type="button"
            className="cursor-pointer"
            onClick={() => handleRemoveChip(item)}
            aria-label={t("CHIPS_INPUT.REMOVE", { item })}
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      ))}
    </>
  );
};
export interface ChipsInputFieldProps {
  className?: string;
  /** Lets a `<Label htmlFor>` name the field. */
  id?: string;
}
export const ChipsInputField = ({ className, id }: ChipsInputFieldProps) => {
  const { t } = useT("os.shared");
  const { inputValue, handleInputChange, handleKeyDown, error, errorId } = useChipsContext();
  return (
    <>
      <Input
        id={id}
        value={inputValue}
        onChange={(e) => handleInputChange(e.target.value)}
        onKeyDown={handleKeyDown}
        placeholder={t("CHIPS_INPUT.TYPE_AND_PRESS_ENTER")}
        aria-invalid={error ? true : undefined}
        aria-describedby={error ? errorId : undefined}
        className={cn(
          "h-fit min-w-40 flex-1 border-0 p-0 py-0.5 text-sm focus-visible:ring-0 focus-visible:ring-offset-0",
          error && "text-error",
          className,
        )}
      />
      {error && (
        <div id={errorId} className="mt-1 w-full text-xs text-error">
          {error}
        </div>
      )}
    </>
  );
};
interface ChipsInputRootProps {
  children: React.ReactNode;
  value: string[];
  onChange: (value: string[]) => void;
  validatorRegex?: RegExp;
  customValidator?: (value: string) => boolean;
  validatorRegexErrorMessage?: string;
  className?: string;
  /** Maps the trimmed input to the chip it adds; validation sees the mapped value. */
  normalize?: (value: string) => string;
  /**
   * Returns the message to show, or null when the value may be added. Checked against the
   * current chips on every keystroke and again on Enter. Replaces `customValidator` and
   * `validatorRegex` when given.
   */
  validate?: (value: string, current: string[]) => string | null;
  /** Called with the raw input text on every change, including the clear after a chip is added. */
  onInputValueChange?: (value: string) => void;
}
export const ChipsInput = ({
  children,
  value = [],
  onChange,
  validatorRegex,
  customValidator,
  validatorRegexErrorMessage,
  className,
  normalize,
  validate,
  onInputValueChange,
}: ChipsInputRootProps) => {
  const { t } = useT("os.shared");
  const errorId = useId();
  const errorMessage = validatorRegexErrorMessage ?? t("CHIPS_INPUT.INVALID_FORMAT");
  const [inputValue, setInputValue] = useState("");
  const [error, setError] = useState<string | null>(null);
  const toChip = useCallback(
    (val: string) => (normalize ? normalize(val.trim()) : val.trim()),
    [normalize],
  );
  const setInput = useCallback(
    (val: string) => {
      setInputValue(val);
      onInputValueChange?.(val);
    },
    [onInputValueChange],
  );
  const handleInputChange = useCallback(
    (val: string) => {
      setInput(val);
      if (val.trim()) {
        if (validate) {
          setError(validate(toChip(val), value));
        } else if (customValidator) {
          if (!customValidator(val.trim())) {
            setError(errorMessage);
          } else {
            setError(null);
          }
        } else if (validatorRegex) {
          if (!validatorRegex.test(val.trim())) {
            setError(errorMessage);
          } else {
            setError(null);
          }
        }
      } else {
        setError(null);
      }
    },
    [setInput, validate, toChip, value, customValidator, validatorRegex, errorMessage],
  );
  const handleKeyDown = useCallback(
    (e: React.KeyboardEvent<HTMLInputElement>) => {
      if (e.key === "Enter") {
        e.preventDefault();
        if (!inputValue.trim()) return;
        const chip = toChip(inputValue);
        // The chips may have changed since the last keystroke (a removal, a server refresh).
        const current = validate ? validate(chip, value) : error;
        if (current) {
          setError(current);
          return;
        }
        onChange([...value, chip]);
        setInput("");
        setError(null);
      }
    },
    [inputValue, toChip, validate, value, error, onChange, setInput],
  );
  const handleRemoveChip = useCallback(
    (item: string) => {
      const updated = value.filter((i) => i !== item);
      onChange(updated);
    },
    [value, onChange],
  );
  const contextValue = useMemo(
    () => ({
      value,
      inputValue,
      error,
      errorId,
      handleInputChange,
      handleKeyDown,
      handleRemoveChip,
    }),
    [value, inputValue, error, errorId, handleInputChange, handleKeyDown, handleRemoveChip],
  );
  return (
    <ChipsContext.Provider value={contextValue}>
      <div
        className={cn(
          "flex w-full flex-wrap content-start gap-2 rounded-sm border px-3 py-2",
          error && "border-error",
          className,
        )}
      >
        {children}
      </div>
    </ChipsContext.Provider>
  );
};
