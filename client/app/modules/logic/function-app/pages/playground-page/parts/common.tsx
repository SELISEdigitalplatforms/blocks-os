import { useMemo } from "react";
import { cn } from "@/lib/utils";

const BADGE_CLASS: Record<string, string> = {
  GET: "text-sky-700 dark:text-sky-300",
  POST: "text-emerald-700 dark:text-emerald-300",
  PUT: "text-amber-700 dark:text-amber-300",
  PATCH: "text-violet-700 dark:text-violet-300",
  DELETE: "text-red-700 dark:text-red-300",
  HEAD: "text-slate-600 dark:text-slate-300",
  ACTION: "text-violet-700 dark:text-violet-300",
  SCHED: "text-amber-700 dark:text-amber-300",
  WS: "text-teal-700 dark:text-teal-300",
};

/** Method or ACTION / SCHED / WS, as small bold mono text (tabs, lists, history). */
export const KindBadge = ({ text, className }: Readonly<{ text: string; className?: string }>) => (
  <span className={cn("shrink-0 font-mono text-[10px] font-bold uppercase", BADGE_CLASS[text] ?? "text-medium-emphasis", className)}>{text}</span>
);

interface ICodeAreaProps {
  value: string;
  onChange?: (value: string) => void;
  label: string;
  readOnly?: boolean;
  minRows?: number;
  className?: string;
}

/** A plain code box with line numbers (JSON, text, payloads). */
export const CodeArea = ({ value, onChange, label, readOnly, minRows = 6, className }: Readonly<ICodeAreaProps>) => {
  const lines = useMemo(() => Math.max(minRows, value.split("\n").length), [value, minRows]);
  const numbers = useMemo(() => Array.from({ length: lines }, (_, index) => String(index + 1)), [lines]);
  return (
    <div className={cn("flex overflow-auto rounded-md border bg-background font-mono text-xs", className)}>
      <div aria-hidden="true" className="select-none border-r bg-surface-app px-2 py-2 text-right leading-5 text-low-emphasis">
        {numbers.map((number) => (
          <div key={number}>{number}</div>
        ))}
      </div>
      <textarea
        aria-label={label}
        spellCheck={false}
        readOnly={readOnly}
        rows={lines}
        className="min-w-0 flex-1 resize-none whitespace-pre bg-transparent px-3 py-2 leading-5 outline-hidden"
        value={value}
        onChange={(event) => onChange?.(event.target.value)}
      />
    </div>
  );
};

/** Small segmented control (Pretty / Raw / Preview, JSON / Text, Collections / History). */
export const Segmented = <T extends string>({
  value,
  options,
  onChange,
  label,
}: Readonly<{ value: T; options: readonly { value: T; label: string }[]; onChange: (value: T) => void; label: string }>) => (
  <fieldset className="inline-flex w-fit rounded-md bg-muted p-0.5">
    <legend className="sr-only">{label}</legend>
    {options.map((option) => (
      <button
        key={option.value}
        type="button"
        aria-pressed={value === option.value}
        className={cn("rounded-sm px-2.5 py-1 text-xs font-medium", value === option.value ? "bg-background text-foreground shadow-xs" : "text-medium-emphasis")}
        onClick={() => onChange(option.value)}
      >
        {option.label}
      </button>
    ))}
  </fieldset>
);

/** `1.2 KB`, `312 B`. */
export const formatBytes = (bytes: number) => (bytes >= 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${bytes} B`);

/** `38 ms`, `1.94 s`. */
export const formatMs = (ms: number) => (ms >= 1000 ? `${(ms / 1000).toFixed(2)} s` : `${ms} ms`);
