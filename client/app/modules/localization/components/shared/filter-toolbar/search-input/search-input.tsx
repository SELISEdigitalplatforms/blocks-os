import { useRef, MouseEvent, useState, useEffect, useMemo } from "react";
import { Search, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import { cn, debounce } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface SearchInputProps {
  onChange: (value: string) => void;
  placeholder?: string;
  value: string;
  className?: string;
  disabled?: boolean;
  /** Text direction of the typed value; defaults to the page direction. */
  dir?: "ltr" | "rtl" | "auto";
}

export const SearchInput: React.FC<SearchInputProps> = ({
  onChange,
  placeholder,
  value,
  className = "",
  disabled = false,
  dir,
}) => {
  const { t } = useT("localization.shared");
  const [state, setState] = useState(value);
  const [prevValue, setPrevValue] = useState(value);
  const inputRef = useRef<HTMLInputElement>(null);

  // Sync local state when the controlled value changes (adjust-state-during-render
  // pattern; avoids a state-setting effect).
  if (prevValue !== value) {
    setPrevValue(value);
    setState(value);
  }

  // Callers pass a new inline onChange on every render, closing over that render's
  // filters. The debounced wrapper stays stable for the component's lifetime and
  // calls the latest onChange when it fires, so a pending search never writes back
  // a stale render's filters (for example, clearing a date range chosen meanwhile).
  const onChangeRef = useRef(onChange);
  useEffect(() => {
    onChangeRef.current = onChange;
  });

  const debounced = useMemo(
    () =>
      debounce(
        (latest: { current: (val: string) => void }, val: string) => latest.current(val),
        300,
      ),
    [],
  );

  useEffect(() => {
    return () => {
      debounced.cancel();
    };
  }, [debounced]);

  const handleChange = (event: React.ChangeEvent<HTMLInputElement>) => {
    event.stopPropagation();
    setState(event.target.value);
    debounced(onChangeRef, event.target.value);
  };

  const handleClear = (e: MouseEvent) => {
    e.stopPropagation();
    debounced.cancel();
    setState("");
    onChange("");
    inputRef.current?.focus();
  };

  return (
    <div
      className={cn(
        "flex items-center rounded-sm border px-2",
        disabled && "cursor-not-allowed opacity-50",
      )}
    >
      <Search className="mr-2 h-4 w-4 text-muted-foreground" />
      <Input
        ref={inputRef}
        placeholder={placeholder ?? t("FILTER_SEARCH_INPUT.PLACEHOLDER")}
        value={state}
        onChange={handleChange}
        disabled={disabled}
        dir={dir}
        className={cn(
          "h-8 w-52 border-none p-0 focus-visible:ring-0 focus-visible:ring-offset-0",
          className,
        )}
      />

      <Button
        type="button"
        variant="ghost"
        size="xs"
        className={cn("h-full p-1 pr-0 hover:bg-transparent", !state && "invisible")}
        onClick={handleClear}
        aria-label={t("FILTER_SEARCH_INPUT.CLEAR_SEARCH")}
        disabled={disabled}
      >
        <X className="h-4 w-4 text-muted-foreground" />
      </Button>
    </div>
  );
};
