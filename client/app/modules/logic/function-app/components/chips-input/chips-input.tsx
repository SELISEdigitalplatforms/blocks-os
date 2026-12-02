import { useId, useState } from "react";
import { X } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Input } from "@/components/ui-kits/input/input";

interface IChipsInputProps {
  label: string;
  values: string[];
  onChange: (values: string[]) => void;
  placeholder?: string;
  /** Offered while typing (function names, tags in use). */
  suggestions?: string[];
  /** Allowed text of one value. */
  pattern?: RegExp;
  removeLabel: (value: string) => string;
  max?: number;
}

/** A list of short texts as chips: type and press Enter (or comma) to add, × to remove. */
export const ChipsInput = ({ label, values, onChange, placeholder, suggestions = [], pattern, removeLabel, max = 500 }: IChipsInputProps) => {
  const listId = useId();
  const [draft, setDraft] = useState("");

  const add = () => {
    const value = draft.trim().replace(/,$/, "");
    setDraft("");
    if (!value || values.includes(value) || values.length >= max) return;
    if (pattern && !pattern.test(value)) return;
    onChange([...values, value]);
  };

  return (
    <div className="flex min-h-9 flex-wrap items-center gap-1.5 rounded-md border bg-background px-2 py-1">
      {values.map((value) => (
        <Badge key={value} variant="secondary" className="gap-1 rounded-md font-mono">
          {value}
          <button type="button" aria-label={removeLabel(value)} onClick={() => onChange(values.filter((item) => item !== value))}>
            <X className="h-3 w-3" />
          </button>
        </Badge>
      ))}
      <Input
        aria-label={label}
        list={suggestions.length ? listId : undefined}
        className="h-7 min-w-[120px] flex-1 border-0 px-1 shadow-none focus-visible:ring-0"
        placeholder={values.length ? "" : placeholder}
        value={draft}
        onChange={(event) => setDraft(event.target.value)}
        onBlur={add}
        onKeyDown={(event) => {
          if (event.key === "Enter" || event.key === ",") {
            event.preventDefault();
            add();
          }
          if (event.key === "Backspace" && !draft && values.length) onChange(values.slice(0, -1));
        }}
      />
      {suggestions.length > 0 && (
        <datalist id={listId}>
          {suggestions
            .filter((item) => !values.includes(item))
            .map((item) => (
              <option key={item} value={item} />
            ))}
        </datalist>
      )}
    </div>
  );
};
