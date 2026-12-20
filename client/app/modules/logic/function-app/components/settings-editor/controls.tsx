import { useId, useState } from "react";
import { X } from "lucide-react";

interface ISegmentsProps<T extends string> {
  label: string;
  value: T;
  options: { value: T; label: string; count?: number; disabled?: boolean; hint?: string }[];
  onChange: (value: T) => void;
}

/** A segmented choice with an optional count per option (Before 3 · After 1 · On error 1). */
export const Segments = <T extends string>({ label, value, options, onChange }: Readonly<ISegmentsProps<T>>) => (
  <fieldset className="se-segments m-0 min-w-0 p-0" aria-label={label}>
    {options.map((option) => (
      <button
        key={option.value}
        type="button"
        className="se-segment"
        aria-pressed={option.value === value}
        disabled={option.disabled}
        title={option.disabled ? option.hint : undefined}
        onClick={() => onChange(option.value)}
      >
        <span>{option.label}</span>
        {option.count !== undefined && <span className="se-count">{option.count}</span>}
      </button>
    ))}
  </fieldset>
);

interface ITagInputProps {
  label: string;
  values: readonly string[];
  onChange: (values: string[]) => void;
  placeholder: string;
  removeLabel: (value: string) => string;
  suggestions?: readonly string[];
  pattern?: RegExp;
  max?: number;
}

/** Short names as chips: type and press Enter (or comma) to add, × to remove. */
export const TagInput = ({ label, values, onChange, placeholder, removeLabel, suggestions = [], pattern, max = 100 }: Readonly<ITagInputProps>) => {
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
    <div className="se-tag-input">
      {values.map((value) => (
        <span key={value} className="se-tag se-mono">
          {value}
          <button type="button" className="se-link" aria-label={removeLabel(value)} onClick={() => onChange(values.filter((item) => item !== value))}>
            <X size={11} aria-hidden />
          </button>
        </span>
      ))}
      <input
        aria-label={label}
        list={suggestions.length ? listId : undefined}
        value={draft}
        placeholder={placeholder}
        onChange={(event) => setDraft(event.target.value)}
        onBlur={add}
        onKeyDown={(event) => {
          if (event.key === "Enter" || event.key === ",") {
            event.preventDefault();
            add();
          }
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
