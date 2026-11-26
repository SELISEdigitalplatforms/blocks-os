"use client";

import React, { memo, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ChevronDown, X } from "lucide-react";
import {
  Command,
  CommandGroup,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import {
  FieldProps,
  JsonFieldGroup,
  JsonFieldKind,
  JsonFieldRow,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { ExpressionHighlighter, VariablePickerConfig } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter";
import {
  buildJsonFieldsPayload,
  flattenRows,
  getPathValue,
  isFieldGroup,
  parseJsonFieldsPayload,
  rowPath,
  setPathValue,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/json-fields-payload";
import { SecretPicker, showsVariablePicker } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/secret-picker";

type Translate = (key: string, values?: Readonly<Record<string, string | number>>) => string;
type Mode = "fixed" | "fx";

/** The label of a row's expression toggle. A code token like the braces and commas, not prose. */
const EXPRESSION_TOKEN = "fx";
const NO_DATA: Record<string, unknown> = {};

const sameValue = (a: unknown, b: unknown): boolean => {
  if (Array.isArray(a) && Array.isArray(b)) {
    return a.length === b.length && a.every((item, index) => Object.is(item, b[index]));
  }
  return Object.is(a, b);
};

/** An optional row waits on the `// add:` line while it holds nothing beyond its default. */
const isEmptyValue = (row: JsonFieldRow, value: unknown): boolean =>
  value === undefined ||
  value === null ||
  value === "" ||
  (Array.isArray(value) && value.length === 0) ||
  sameValue(value, row.defaultValue);

const isOptionValue = (row: JsonFieldRow, value: string) =>
  (row.options ?? []).some((option) => String(option.value) === value);

type Resolved = { mode: Mode; value: unknown };

/** Text of a stored value that is not a string, for display only. */
const toText = (value: unknown): string => {
  if (typeof value === "string") return value;
  if (typeof value === "number" || typeof value === "boolean") return `${value}`;
  return value === undefined || value === null ? "" : JSON.stringify(value);
};

const asExpression = (value: unknown): Resolved | null =>
  typeof value === "string" ? { mode: "fx", value } : null;

/** Per kind: the mode and shown value of a stored (non-null) value, or null when its type doesn't fit. */
const CLASSIFIERS: Record<JsonFieldKind, (row: JsonFieldRow, value: unknown) => Resolved | null> = {
  text: (_row, value) => (typeof value === "string" ? { mode: "fixed", value } : null),
  // Duplicates (e.g. from an imported workflow) are shown once; nothing is written.
  list: (_row, value) =>
    Array.isArray(value) ? { mode: "fixed", value: Array.from(new Set(value.map(toText))) } : asExpression(value),
  bool: (_row, value) => (typeof value === "boolean" ? { mode: "fixed", value } : asExpression(value)),
  int: (_row, value) =>
    typeof value === "number" && Number.isFinite(value) ? { mode: "fixed", value } : asExpression(value),
  enum: (row, value) => {
    if (typeof value !== "string") return null;
    return isOptionValue(row, value) ? { mode: "fixed", value } : { mode: "fx", value };
  },
};

/**
 * The row's mode and the value it shows, from the stored value's JSON type (no flag is saved).
 * A missing, `null` or ill-typed value shows `defaultValue` without writing it.
 */
const resolveRow = (row: JsonFieldRow, stored: unknown): Resolved => {
  const classify = (value: unknown) =>
    value === undefined || value === null ? null : (CLASSIFIERS[row.kind]?.(row, value) ?? null);
  return classify(stored) ?? classify(row.defaultValue) ?? { mode: "fixed", value: row.defaultValue };
};

/** Everything about a row that changes what it renders. Functions are read at call time instead. */
const rowSignature = (row: JsonFieldRow) =>
  JSON.stringify([
    row.key,
    row.label,
    row.kind,
    row.defaultValue,
    row.required,
    row.optional,
    row.info,
    row.options,
  ]);

const kindDescription = (row: JsonFieldRow, t: Translate) => {
  switch (row.kind) {
    case "list":
      return t("JSON_FIELDS_FIELD.KIND_LIST");
    case "bool":
      return t("JSON_FIELDS_FIELD.KIND_BOOL");
    case "int":
      return t("JSON_FIELDS_FIELD.KIND_INT");
    case "enum":
      return t("JSON_FIELDS_FIELD.KIND_ENUM", {
        options: (row.options ?? []).map((option) => option.label).join(" | "),
      });
    default:
      return t("JSON_FIELDS_FIELD.KIND_TEXT");
  }
};

const hasPlainText = (dataTransfer: DataTransfer | null) =>
  !!dataTransfer && Array.from(dataTransfer.types ?? []).includes("text/plain");

const valueControlId = (fieldId: string, key: string) => `${fieldId}-${key}`;

/** Focuses a row's first value control, with the caret at the end of a text value. */
const focusValueControl = (container: HTMLElement | null) => {
  const control = container?.querySelector<HTMLElement>("[data-json-value]");
  if (!control) return;
  control.focus();
  if (control instanceof HTMLTextAreaElement || control instanceof HTMLInputElement) {
    const end = control.value.length;
    control.setSelectionRange?.(end, end);
  }
};

/** A value box: plain text at rest, an input box while focused or while text is dragged over its row. */
const VALUE_BOX_CLASSES =
  "rounded-sm bg-transparent focus-within:bg-background focus-within:ring-1 focus-within:ring-input group-data-[dragover=true]/row:bg-background group-data-[dragover=true]/row:ring-1 group-data-[dragover=true]/row:ring-primary";

/** A dashed "add" button that turns primary on hover: `// add:` options and a list's add button. */
const DASHED_BUTTON_CLASSES =
  "inline-flex items-center gap-0.5 rounded-sm border border-dashed border-input px-1.5 font-mono text-xs not-italic leading-[22px] text-muted-foreground transition-colors hover:border-primary hover:text-primary focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:hover:border-input disabled:hover:text-muted-foreground";

/** Token colours of the block, as in a code editor. */
const STRING_CLASSES = "text-green-600 dark:text-green-400";
const KEY_CLASSES = "text-violet-600 dark:text-violet-300";
const LITERAL_CLASSES = "text-sky-600 dark:text-sky-400";

// ── One-line text input ──────────────────────────────────────────────────────────────────────

interface OneLineInputProps {
  id: string;
  value: string;
  onChange: (next: string) => void;
  placeholder: string;
  placeholderClassName: string;
  ariaLabel: string;
  describedBy: string;
  disabled: boolean;
  className?: string;
}

/**
 * A value input that sizes to its content. It is a one-row textarea with wrapping off, so pasted
 * newlines are kept byte for byte (an `<input>` strips them) while the row stays on one line; a long
 * value widens the row and the whole block scrolls sideways. Enter is not inserted, as in a one-line
 * input. It reads as plain text until focused, when it shows an input box.
 */
const OneLineInput = ({
  id,
  value,
  onChange,
  placeholder,
  placeholderClassName,
  ariaLabel,
  describedBy,
  disabled,
  className,
}: Readonly<OneLineInputProps>) => {
  const longestLine = Math.max(
    placeholder.length,
    ...value.split("\n").map((line) => line.length),
  );
  return (
    <span
      className={cn("inline-block shrink-0 align-middle", className)}
      style={{ width: `calc(${longestLine + 1}ch + 0.75rem)` }}
    >
      <ExpressionHighlighter value={value} isMultiline compact wrapperClassName={VALUE_BOX_CLASSES}>
        <textarea
          id={id}
          data-json-value="text"
          rows={1}
          wrap="off"
          value={value}
          placeholder={placeholder}
          aria-label={ariaLabel}
          aria-describedby={describedBy}
          disabled={disabled}
          onChange={(event) => onChange(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Enter" && !event.nativeEvent.isComposing) event.preventDefault();
          }}
          // Marks the caret as the author's own, so a later drop on the row lands there.
          onFocus={(event) => {
            event.currentTarget.dataset.caret = "set";
          }}
          className={cn(
            "block h-6 w-full cursor-text resize-none overflow-hidden whitespace-pre bg-transparent px-1.5 py-0 font-mono text-sm leading-6 outline-hidden placeholder:italic disabled:cursor-not-allowed",
            placeholderClassName,
          )}
        />
      </ExpressionHighlighter>
    </span>
  );
};

/**
 * The `{{$VAR.name}}` key button of a text or fx row, outside the value box after its closing quote.
 * Shown while the line is hovered or holds focus; a pick replaces the whole value, as elsewhere.
 */
const KeyButton = ({ picker, controlId }: Readonly<{ picker: VariablePickerConfig; controlId: string }>) => {
  const [open, setOpen] = useState(false);
  return (
    <span
      className={cn(
        "ml-1 inline-flex shrink-0 opacity-0 transition-opacity group-hover/line:opacity-100 group-focus-within/line:opacity-100",
        open && "opacity-100",
      )}
    >
      <SecretPicker
        target={picker.target}
        onOpenChange={setOpen}
        className="h-5 w-5"
        onPick={(token) => {
          picker.onChange(token);
          setTimeout(() => {
            const control = document.getElementById(controlId);
            if (!(control instanceof HTMLTextAreaElement)) return;
            control.focus();
            control.setSelectionRange(token.length, token.length);
          }, 0);
        }}
      />
    </span>
  );
};

// ── Value controls ───────────────────────────────────────────────────────────────────────────

interface ListValueProps {
  id: string;
  label: string;
  values: string[];
  disabled: boolean;
  describedBy: string;
  onValues: (next: string[]) => void;
  t: Translate;
}

/**
 * A list as chips. Text typed in the trailing input becomes one entry on Enter (or when the input loses
 * focus); Backspace in the empty input removes the last entry. An entry may hold `{{ … }}` expressions,
 * which the server fills in as text. Entries are trimmed and kept once.
 */
const ListValue = ({ id, label, values, disabled, describedBy, onValues, t }: Readonly<ListValueProps>) => {
  const [draft, setDraft] = useState("");

  const commit = () => {
    const text = draft.trim();
    setDraft("");
    if (!text || disabled || values.includes(text)) return;
    onValues([...values, text]);
  };

  const remove = (value: string) => {
    if (!disabled) onValues(values.filter((v) => v !== value));
  };

  return (
    <span className="inline-flex shrink-0 items-center gap-1.5">
      <span className="text-low-emphasis">[</span>
      {values.map((value) => (
        <span
          key={value}
          data-json-chip
          className={cn(
            "inline-flex max-w-56 items-center rounded-sm border border-input py-0 pl-1.5 pr-0.5 leading-[22px]",
            value.includes("{{") ? "bg-primary/10" : "bg-background",
            STRING_CLASSES,
          )}
        >
          <span aria-hidden="true">&quot;</span>
          <span className="truncate">{value}</span>
          <span aria-hidden="true" className="mr-1">
            &quot;
          </span>
          <button
            type="button"
            disabled={disabled}
            aria-label={t("JSON_FIELDS_FIELD.REMOVE_VALUE", { value })}
            onClick={() => remove(value)}
            className="grid h-4 w-4 place-items-center rounded-sm text-low-emphasis hover:bg-muted hover:text-high-emphasis focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed"
          >
            <X className="h-3 w-3" />
          </button>
        </span>
      ))}
      <input
        id={id}
        type="text"
        data-json-value="list"
        value={draft}
        disabled={disabled}
        placeholder={t("JSON_FIELDS_FIELD.ADD_ENTRY")}
        aria-label={t("JSON_FIELDS_FIELD.ADD_VALUE", { label })}
        aria-describedby={describedBy}
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.nativeEvent.isComposing) return;
          if (event.key === "Enter") {
            event.preventDefault();
            commit();
          } else if (event.key === "Backspace" && draft === "" && values.length > 0) {
            event.preventDefault();
            remove(values[values.length - 1]);
          }
        }}
        onBlur={commit}
        size={Math.max(draft.length, t("JSON_FIELDS_FIELD.ADD_ENTRY").length, 1)}
        className={cn(
          "h-6 rounded-sm bg-transparent px-1.5 font-mono text-sm leading-6 outline-hidden placeholder:italic placeholder:text-low-emphasis focus:bg-background focus:ring-1 focus:ring-input disabled:cursor-not-allowed",
          STRING_CLASSES,
        )}
      />
      <span className="text-low-emphasis">]</span>
    </span>
  );
};

interface EnumValueProps {
  row: JsonFieldRow;
  id: string;
  label: string;
  value: string;
  disabled: boolean;
  describedBy: string;
  onSelect: (next: string) => void;
}

const EnumValue = ({ row, id, label, value, disabled, describedBy, onSelect }: Readonly<EnumValueProps>) => {
  const [open, setOpen] = useState(false);
  const commandRef = useRef<HTMLDivElement | null>(null);
  return (
    <Popover open={open} onOpenChange={(next) => setOpen(next && !disabled)}>
      <PopoverTrigger asChild>
        <button
          type="button"
          id={id}
          data-json-value="enum"
          disabled={disabled}
          aria-label={label}
          aria-describedby={describedBy}
          aria-haspopup="listbox"
          className={cn(
            "inline-flex items-center gap-1 rounded-sm border border-input bg-background px-1.5 leading-[22px] hover:bg-muted focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed",
            STRING_CLASSES,
          )}
        >
          <span>{JSON.stringify(value)}</span>
          <ChevronDown className="h-3 w-3 text-low-emphasis" />
        </button>
      </PopoverTrigger>
      <PopoverContent
        className="w-64 p-0"
        align="start"
        // The list has no search input, so focus the command root for its arrow keys and Enter.
        onOpenAutoFocus={(event) => {
          event.preventDefault();
          commandRef.current?.focus();
        }}
      >
        <Command ref={commandRef} tabIndex={-1} className="outline-hidden">
          <CommandList>
            <CommandGroup>
              {(row.options ?? []).map((option) => {
                const optionValue = String(option.value);
                return (
                  <CommandItem
                    key={optionValue}
                    value={optionValue}
                    disabled={option.disabled}
                    onSelect={() => {
                      setOpen(false);
                      if (optionValue !== value) onSelect(optionValue);
                    }}
                    className="flex flex-col items-start gap-0.5"
                  >
                    <span className="flex w-full items-center justify-between gap-2">
                      <span>{option.label}</span>
                      <span className="font-mono text-xs text-low-emphasis">{optionValue}</span>
                    </span>
                    {option.description && (
                      <span className="text-xs text-muted-foreground">{option.description}</span>
                    )}
                  </CommandItem>
                );
              })}
            </CommandGroup>
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  );
};

interface IntValueProps {
  id: string;
  label: string;
  value: number;
  disabled: boolean;
  describedBy: string;
  onNumber: (next: number) => void;
  /** Called with the typed text once it contains `{{`; the row moves focus to its expression input. */
  onExpression: (text: string) => void;
}

/**
 * A whole-number input. Nothing is written while the text is empty or not a whole number; an empty
 * input writes `defaultValue` on blur. Typing `{{` switches the row to `fx` with the typed text.
 */
const IntValue = ({ id, label, value, disabled, describedBy, onNumber, onExpression }: Readonly<IntValueProps>) => {
  const [draft, setDraft] = useState<string | null>(null);
  const shown = draft ?? String(value);
  return (
    <input
      id={id}
      data-json-value="int"
      type="text"
      inputMode="numeric"
      value={shown}
      disabled={disabled}
      aria-label={label}
      aria-describedby={describedBy}
      onChange={(event) => {
        const text = event.target.value;
        if (text.includes("{{")) {
          setDraft(null);
          onExpression(text);
        } else if (/^-?\d+$/.test(text.trim())) {
          setDraft(null);
          onNumber(Number(text.trim()));
        } else {
          setDraft(text);
        }
      }}
      onBlur={() => {
        if (draft !== null && draft.trim() === "") onNumber(Number.NaN);
        setDraft(null);
      }}
      className="w-auto min-w-[3ch] rounded-sm bg-transparent px-1.5 font-mono leading-6 tabular-nums text-orange-600 outline-hidden focus:bg-background focus:ring-1 focus:ring-input disabled:cursor-not-allowed dark:text-orange-400"
      size={Math.max(shown.length, 1)}
    />
  );
};

// ── One row ──────────────────────────────────────────────────────────────────────────────────

/** Stable per-block helpers handed to every row, so a keystroke in one row re-renders only that row. */
interface RowContext {
  fieldId: string;
  write: (path: string, value: unknown) => void;
  removeRow: (path: string, row: JsonFieldRow) => void;
  pickerTarget: (row: JsonFieldRow) => string;
}

interface RowControlProps {
  row: JsonFieldRow;
  mode: Mode;
  value: unknown;
  id: string;
  label: string;
  describedBy: string;
  disabled: boolean;
  picker: VariablePickerConfig | null;
  write: (next: unknown) => void;
  onExpressionTyped: (text: string) => void;
}

/** The value control of a row: the `fx` expression input, or the literal control of its kind. */
const RowControl = ({
  row,
  mode,
  value,
  id,
  label,
  describedBy,
  disabled,
  picker,
  write,
  onExpressionTyped,
}: Readonly<RowControlProps>) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  const textInput = (placeholder: string, placeholderClassName: string) => (
    <OneLineInput
      id={id}
      value={toText(value)}
      onChange={write}
      placeholder={placeholder}
      placeholderClassName={placeholderClassName}
      ariaLabel={label}
      describedBy={describedBy}
      disabled={disabled}
    />
  );
  const keyButton = picker && !disabled ? <KeyButton picker={picker} controlId={id} /> : null;

  if (mode === "fx") {
    return (
      <>
        <span className="inline-flex shrink-0 rounded-sm bg-primary/10 px-0.5">
          {textInput(`{{ ${t("JSON_FIELDS_FIELD.EXPRESSION")} }}`, "placeholder:text-low-emphasis")}
        </span>
        {keyButton}
      </>
    );
  }
  switch (row.kind) {
    case "text":
      return (
        <span
          className={cn(
            "inline-flex shrink-0 items-center gap-0.5",
            STRING_CLASSES,
            "**:aria-hidden:text-green-600 dark:**:aria-hidden:text-green-400",
          )}
        >
          <span>&quot;</span>
          {row.required
            ? textInput(t("JSON_FIELDS_FIELD.REQUIRED"), "placeholder:text-red-500/70")
            : textInput(t("JSON_FIELDS_FIELD.EMPTY"), "placeholder:text-low-emphasis")}
          <span>&quot;</span>
          {keyButton}
        </span>
      );
    case "list":
      return (
        <ListValue
          id={id}
          label={label}
          values={value as string[]}
          disabled={disabled}
          describedBy={describedBy}
          onValues={write}
          t={t}
        />
      );
    case "bool":
      return (
        <button
          type="button"
          id={id}
          role="switch"
          data-json-value="bool"
          aria-checked={value === true}
          aria-label={label}
          aria-describedby={describedBy}
          disabled={disabled}
          onClick={() => write(value !== true)}
          className={cn(
            "rounded-sm border border-dashed border-transparent px-1.5 leading-[22px] hover:border-input focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:hover:border-transparent",
            LITERAL_CLASSES,
          )}
        >
          {toText(value === true)}
        </button>
      );
    case "int":
      return (
        <IntValue
          id={id}
          label={label}
          value={value as number}
          disabled={disabled}
          describedBy={describedBy}
          onNumber={(next) => write(Number.isNaN(next) ? row.defaultValue : next)}
          onExpression={onExpressionTyped}
        />
      );
    default:
      return (
        <EnumValue
          row={row}
          id={id}
          label={label}
          value={toText(value)}
          disabled={disabled}
          describedBy={describedBy}
          onSelect={write}
        />
      );
  }
};

interface RowLineProps {
  row: JsonFieldRow;
  /** The row's place in the payload (`key`, or `group.key`). */
  path: string;
  signature: string;
  stored: unknown;
  disabled: boolean;
  picker: boolean;
  focusRequest: number;
  context: RowContext;
  trailing: React.ReactNode;
}

/** A row action (fx, ×): shown while its line is hovered or holds focus. */
const ACTION_CLASSES =
  "grid h-[22px] min-w-[22px] place-items-center rounded-sm bg-background px-1 text-low-emphasis opacity-0 shadow-xs transition-opacity hover:bg-muted hover:text-high-emphasis focus-visible:opacity-100 focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring group-hover/line:opacity-100 group-focus-within/line:opacity-100 disabled:cursor-not-allowed";

type Caret = { start: number; end: number };

/**
 * The text a drop leaves in a row. With a caret the author placed in the row's text input, the text
 * goes there (replacing a selection). Otherwise it is appended to a text row's value with a space, is
 * added as one entry of a list, and replaces the value of any other row.
 */
const droppedValue = (row: JsonFieldRow, mode: Mode, value: unknown, text: string, caret: Caret | null) => {
  const current = toText(value);
  if (caret && (row.kind === "text" || mode === "fx")) {
    return current.slice(0, caret.start) + text + current.slice(caret.end);
  }
  if (row.kind === "list" && mode === "fixed" && Array.isArray(value)) {
    const entry = text.trim();
    return !entry || value.includes(entry) ? value : [...value, entry];
  }
  if (row.kind !== "text") return text;
  return current ? `${current} ${text}` : text;
};

/** The row's text input and its caret, when the author has been in it. */
const authorCaret = (container: HTMLElement): { input: HTMLTextAreaElement; caret: Caret } | null => {
  const input = container.querySelector<HTMLTextAreaElement>('textarea[data-json-value="text"]');
  if (input?.dataset.caret !== "set") return null;
  return { input, caret: { start: input.selectionStart, end: input.selectionEnd } };
};

const RowLineImpl = ({
  row,
  path,
  stored,
  disabled,
  picker,
  focusRequest,
  context,
  trailing,
}: Readonly<RowLineProps>) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  const containerRef = useRef<HTMLDivElement | null>(null);
  const [dragOver, setDragOver] = useState(false);
  const { mode, value } = resolveRow(row, stored);
  const label = row.label || row.key;
  const id = valueControlId(context.fieldId, path);
  const describedBy = `${id}-help`;
  const write = (next: unknown) => {
    if (!disabled) context.write(path, next);
  };

  // Focus the value after `// add:` shows the row, and the expression input after the author switched
  // the row to `fx` (the fx toggle, or `{{` typed in an int row, which unmounts the focused input).
  const pendingFxFocus = useRef(false);
  useEffect(() => {
    if (focusRequest > 0) focusValueControl(containerRef.current);
  }, [focusRequest]);
  useEffect(() => {
    if (mode !== "fx" || !pendingFxFocus.current) return;
    pendingFxFocus.current = false;
    focusValueControl(containerRef.current);
  }, [mode]);
  const writeAndFocusFx = (next: unknown) => {
    pendingFxFocus.current = true;
    write(next);
  };

  // The whole row is a drop target. Its handlers are attached natively: the row is a layout element,
  // and dropping is a pointer-only shortcut (every value can also be typed).
  const dropState = useRef({ disabled, dragOver, onDropText: (_text: string) => {} });
  useLayoutEffect(() => {
    dropState.current = {
      disabled,
      dragOver,
      onDropText: (text) => {
        const container = containerRef.current;
        const target = container ? authorCaret(container) : null;
        const next = droppedValue(row, mode, value, text, target?.caret ?? null);
        // Nothing changed (e.g. a list entry that is already there): don't mark the node unsaved.
        if (next !== value) write(next);
        if (!target) return;
        // Back in the input, with the caret after the dropped text.
        const end = target.caret.start + text.length;
        setTimeout(() => {
          target.input.focus();
          target.input.setSelectionRange(end, end);
        }, 0);
      },
    };
  });
  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const onDragOver = (event: DragEvent) => {
      if (dropState.current.disabled || !hasPlainText(event.dataTransfer)) return;
      event.preventDefault();
      if (event.dataTransfer) event.dataTransfer.dropEffect = "copy";
      if (!dropState.current.dragOver) setDragOver(true);
    };
    const onDragLeave = (event: DragEvent) => {
      if (!el.contains(event.relatedTarget as Node | null)) setDragOver(false);
    };
    const onDrop = (event: DragEvent) => {
      setDragOver(false);
      if (dropState.current.disabled || !hasPlainText(event.dataTransfer)) {
        // Files and HTML-only drags are ignored, and never open in the page.
        event.preventDefault();
        return;
      }
      // Every drop is handled here, also one on the text input: the browser's own insertion depends on
      // focus and on where the pointer lands, and the input is only as wide as its text.
      event.preventDefault();
      const text = event.dataTransfer?.getData("text/plain");
      if (text) dropState.current.onDropText(text);
    };
    el.addEventListener("dragover", onDragOver);
    el.addEventListener("dragenter", onDragOver);
    el.addEventListener("dragleave", onDragLeave);
    el.addEventListener("drop", onDrop);
    return () => {
      el.removeEventListener("dragover", onDragOver);
      el.removeEventListener("dragenter", onDragOver);
      el.removeEventListener("dragleave", onDragLeave);
      el.removeEventListener("drop", onDrop);
    };
  }, []);

  const help = [kindDescription(row, t), row.info].filter(Boolean).join(". ");

  return (
    <div
      ref={containerRef}
      data-testid={`json-row-${path}`}
      data-dragover={dragOver}
      className={cn("group/row flex flex-1 items-center self-stretch rounded-sm", dragOver && "bg-primary/10")}
    >
      <Tooltip>
        <TooltipTrigger asChild>
          <span
            tabIndex={-1}
            className={cn(
              "shrink-0 cursor-help whitespace-nowrap",
              KEY_CLASSES,
              row.required && "after:ml-px after:align-super after:text-[11px] after:text-red-500 after:content-['*']",
            )}
          >
            &quot;{label}&quot;
          </span>
        </TooltipTrigger>
        <TooltipContent side="top" className="max-w-xs text-xs">
          {help}
        </TooltipContent>
      </Tooltip>
      <span id={describedBy} className="sr-only">
        {help}
      </span>
      <span className="ml-px mr-2 text-low-emphasis">:</span>
      <RowControl
        row={row}
        mode={mode}
        value={value}
        id={id}
        label={label}
        describedBy={describedBy}
        disabled={disabled}
        picker={picker ? { target: context.pickerTarget(row), onChange: write } : null}
        write={write}
        onExpressionTyped={writeAndFocusFx}
      />
      {trailing}
      {/* Pinned to the line's right edge, and to the visible edge while the block scrolls sideways. */}
      <span className="sticky right-1 ml-auto flex shrink-0 items-center gap-0.5 pl-3">
        {row.kind !== "text" && (
          <button
            type="button"
            disabled={disabled}
            aria-pressed={mode === "fx"}
            aria-label={t("JSON_FIELDS_FIELD.USE_EXPRESSION_FOR", { label })}
            onClick={() => (mode === "fx" ? write(row.defaultValue) : writeAndFocusFx(""))}
            className={cn(ACTION_CLASSES, mode === "fx" && "text-primary opacity-100 ring-1 ring-primary/40")}
          >
            <span className="font-serif text-[15px] font-semibold italic leading-none">{EXPRESSION_TOKEN}</span>
          </button>
        )}
        {!row.required && (
          <button
            type="button"
            disabled={disabled}
            aria-label={t("JSON_FIELDS_FIELD.REMOVE_ROW", { label })}
            onClick={() => context.removeRow(path, row)}
            className={ACTION_CLASSES}
          >
            <X className="h-3.5 w-3.5" />
          </button>
        )}
      </span>
    </div>
  );
};

/**
 * Rows re-render only when what they show changed. The row object itself is compared by its
 * signature, because a schema's `rows()` builds new objects on every call.
 */
const RowLine = memo(
  RowLineImpl,
  (prev, next) =>
    prev.signature === next.signature &&
    prev.path === next.path &&
    sameValue(prev.stored, next.stored) &&
    prev.disabled === next.disabled &&
    prev.picker === next.picker &&
    prev.focusRequest === next.focusRequest &&
    prev.context === next.context &&
    prev.trailing === next.trailing,
);

// ── The block ────────────────────────────────────────────────────────────────────────────────

type Line =
  | { type: "brace"; text: string; depth: number; key: string }
  | { type: "row"; row: JsonFieldRow; path: string; depth: number; comma: boolean }
  | { type: "group"; group: JsonFieldGroup; depth: number }
  | { type: "add"; rows: Array<{ path: string; row: JsonFieldRow }>; depth: number };

const COMMA = <span className="text-low-emphasis">,</span>;
const INDENT_CLASSES = ["pl-0", "pl-[18px]", "pl-9"];

/**
 * The block's lines: braces, visible rows (groups nested, a comma after all but the last at each
 * level), and one `// add:` line for every hidden row.
 */
const buildLines = (
  items: Array<JsonFieldRow | JsonFieldGroup>,
  isHidden: (row: JsonFieldRow, path: string) => boolean,
): Line[] => {
  const lines: Line[] = [{ type: "brace", text: "{", depth: 0, key: "open" }];
  const waiting: Array<{ path: string; row: JsonFieldRow }> = [];
  const keepVisible = (row: JsonFieldRow, group?: JsonFieldGroup) => {
    const path = rowPath(row, group);
    if (!isHidden(row, path)) return true;
    waiting.push({ path, row });
    return false;
  };
  const visible = items.flatMap((item): Array<JsonFieldRow | JsonFieldGroup> => {
    if (!isFieldGroup(item)) return keepVisible(item) ? [item] : [];
    const rows = item.rows.filter((row) => keepVisible(row, item));
    return rows.length > 0 ? [{ ...item, rows }] : [];
  });
  visible.forEach((item, index) => {
    const last = index === visible.length - 1;
    if (isFieldGroup(item)) {
      lines.push({ type: "group", group: item, depth: 1 });
      item.rows.forEach((row, rowIndex) => {
        lines.push({ type: "row", row, path: rowPath(row, item), depth: 2, comma: rowIndex < item.rows.length - 1 });
      });
      lines.push({ type: "brace", text: last ? "}" : "},", depth: 1, key: `close-${item.group}` });
    } else {
      lines.push({ type: "row", row: item, path: rowPath(item), depth: 1, comma: !last });
    }
  });
  if (waiting.length > 0) lines.push({ type: "add", rows: waiting, depth: 1 });
  lines.push({ type: "brace", text: "}", depth: 0, key: "close" });
  return lines;
};

const lineKey = (line: Line) => {
  switch (line.type) {
    case "brace":
      return `brace-${line.key}`;
    case "group":
      return `group-${line.group.group}`;
    case "row":
      return `row-${line.path}`;
    default:
      return "add";
  }
};

const GroupKey = ({ group }: Readonly<{ group: JsonFieldGroup }>) => (
  <span className="inline-flex items-center whitespace-nowrap">
    <Tooltip>
      <TooltipTrigger asChild>
        <span tabIndex={-1} className={cn("cursor-help", KEY_CLASSES)}>
          &quot;{group.group}&quot;
        </span>
      </TooltipTrigger>
      {group.info && (
        <TooltipContent side="top" className="max-w-xs text-xs">
          {group.info}
        </TooltipContent>
      )}
    </Tooltip>
    <span className="ml-px mr-2 text-low-emphasis">:</span>
    <span className="text-low-emphasis">{"{"}</span>
  </span>
);

const AddLine = ({
  rows,
  disabled,
  onShow,
  t,
}: Readonly<{
  rows: Array<{ path: string; row: JsonFieldRow }>;
  disabled: boolean;
  onShow: (path: string) => void;
  t: Translate;
}>) => (
  <span className="inline-flex items-center gap-1.5 whitespace-nowrap py-1 italic text-muted-foreground">
    <span className="mr-0.5">
      {"// "}
      {t("JSON_FIELDS_FIELD.ADD")}:
    </span>
    {rows.map(({ path, row }) => (
      <button
        key={path}
        type="button"
        data-add-key={path}
        disabled={disabled}
        onClick={() => onShow(path)}
        className={DASHED_BUTTON_CLASSES}
      >
        {row.label || row.key}
      </button>
    ))}
  </span>
);

/** Loads `rowsContext` once per mount: `{}` until it resolves, and kept on failure (no retry). */
const useRowsContext = (load: FieldProps["field"]["rowsContext"], configRef: React.RefObject<FieldProps["config"]>) => {
  const [rowsContext, setRowsContext] = useState<Record<string, unknown>>(NO_DATA);
  const loadRef = useRef(load);
  const mounted = useRef(false);
  const requested = useRef(false);
  useEffect(() => {
    mounted.current = true;
    const loader = loadRef.current;
    if (loader && !requested.current) {
      requested.current = true;
      Promise.resolve()
        .then(() => loader(configRef.current))
        .then((resolved) => {
          if (mounted.current && resolved && typeof resolved === "object") setRowsContext(resolved);
        })
        .catch(() => {
          // Keep `{}`; no retry within this mount.
        });
    }
    return () => {
      mounted.current = false;
    };
  }, [configRef]);
  return rowsContext;
};

const without = (set: Set<string>, key: string) => {
  if (!set.has(key)) return set;
  const next = new Set(set);
  next.delete(key);
  return next;
};

const including = (set: Set<string>, key: string) => (set.has(key) ? set : new Set(set).add(key));

/**
 * `json-fields`: a node's request payload as one compact JSON-styled block. The block owns one
 * parameter, `data[field.key]`: the payload as JSON template text (see `json-fields-payload`). Each row
 * reads and writes its key of that payload; every write saves the whole payload again, with each row's
 * value or default in display order. A row's mode (literal or `fx` expression) comes from the saved
 * value's JSON type.
 */
export const JsonFieldsField = ({
  field,
  readOnly,
  data,
  config,
  onChange,
  variablePicker,
}: Readonly<FieldProps<unknown>>) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  const disabled = field.disabled === true || !!readOnly;
  const picker = showsVariablePicker(field, readOnly, variablePicker);

  const configRef = useRef(config);
  const onChangeRef = useRef(onChange);
  const disabledRef = useRef(disabled);
  const blockRef = useRef<HTMLFieldSetElement | null>(null);
  const pendingAddFocus = useRef<string | null>(null);
  useLayoutEffect(() => {
    configRef.current = config;
    onChangeRef.current = onChange;
    disabledRef.current = disabled;
  });

  const rowsContext = useRowsContext(field.rowsContext, configRef);
  const buildRows = field.rows;
  const items = useMemo(() => buildRows?.(data, rowsContext) ?? [], [buildRows, data, rowsContext]);
  const saved = data[field.key];
  const values = useMemo(() => parseJsonFieldsPayload(saved), [saved]);

  // Writes build on the latest rows and values, including writes not yet rendered.
  const latest = useRef({ items, values });
  useLayoutEffect(() => {
    latest.current = { items, values };
  }, [items, values]);

  const rowsMap = useMemo(() => new Map(flattenRows(items).map(({ path, row }) => [path, row])), [items]);

  // UI state only, never saved. `added`: optional rows shown in this session (through `// add:` or an
  // edit). `removed`: other rows the author removed with ×, waiting on `// add:` until shown again.
  const [added, setAdded] = useState<Set<string>>(() => new Set());
  const [removed, setRemoved] = useState<Set<string>>(() => new Set());
  const [focusRequests, setFocusRequests] = useState<Record<string, number>>({});

  // A different set of rows (e.g. another operation) starts with every row in its default place.
  const rowKeys = Array.from(rowsMap.keys()).join("\u0000");
  const [shownKeys, setShownKeys] = useState(rowKeys);
  if (shownKeys !== rowKeys) {
    setShownKeys(rowKeys);
    setRemoved(new Set());
  }

  // After × hides a row, keyboard focus moves to its `// add:` button.
  useEffect(() => {
    const key = pendingAddFocus.current;
    if (!key) return;
    pendingAddFocus.current = null;
    const buttons = blockRef.current?.querySelectorAll<HTMLElement>("[data-add-key]") ?? [];
    Array.from(buttons)
      .find((button) => button.dataset.addKey === key)
      ?.focus();
  });

  const showRow = (path: string) => {
    if (disabled) return;
    setRemoved((prev) => without(prev, path));
    if (rowsMap.get(path)?.optional) setAdded((prev) => including(prev, path));
    setFocusRequests((prev) => ({ ...prev, [path]: (prev[path] ?? 0) + 1 }));
  };

  const rowContext = useMemo<RowContext>(() => {
    const save = (path: string, value: unknown) => {
      const next = setPathValue(latest.current.values, path, value);
      latest.current = { ...latest.current, values: next };
      onChangeRef.current(buildJsonFieldsPayload(latest.current.items, next));
    };
    return {
      fieldId: field.id,
      write: (path, value) => {
        if (disabledRef.current) return;
        // A row stays shown while the author edits it, even when the value becomes empty.
        setRemoved((prev) => without(prev, path));
        const row = flattenRows(latest.current.items).find((entry) => entry.path === path)?.row;
        if (row?.optional) setAdded((prev) => including(prev, path));
        save(path, value);
      },
      removeRow: (path, row) => {
        if (disabledRef.current || row.required) return;
        setAdded((prev) => without(prev, path));
        if (!row.optional) setRemoved((prev) => including(prev, path));
        setFocusRequests((prev) => {
          const next = { ...prev };
          delete next[path];
          return next;
        });
        pendingAddFocus.current = path;
        save(path, row.defaultValue);
      },
      pickerTarget: (row) => [field.label || field.key, row.label || row.key].join(" "),
    };
  }, [field.id, field.label, field.key]);

  const lines = buildLines(
    items,
    (row, path) =>
      !row.required &&
      isEmptyValue(row, getPathValue(values, path)) &&
      (removed.has(path) || (!!row.optional && !added.has(path))),
  );

  const renderLine = (line: Line) => {
    switch (line.type) {
      case "brace":
        return <span className="text-low-emphasis">{line.text}</span>;
      case "group":
        return <GroupKey group={line.group} />;
      case "row":
        return (
          <RowLine
            row={line.row}
            path={line.path}
            signature={rowSignature(line.row)}
            stored={getPathValue(values, line.path)}
            disabled={disabled}
            picker={picker}
            focusRequest={focusRequests[line.path] ?? 0}
            context={rowContext}
            trailing={line.comma ? COMMA : null}
          />
        );
      default:
        return <AddLine rows={line.rows} disabled={disabled} onShow={showRow} t={t} />;
    }
  };
  return (
    <fieldset
      ref={blockRef}
      aria-label={field.label || field.key}
      className="m-0 min-w-0 rounded-md border border-input bg-muted/30 p-0 font-mono text-sm"
    >
      {/* The whole block scrolls sideways; every line is as wide as the widest one. */}
      <div className="overflow-x-auto py-1.5">
        <div className="w-max min-w-full">
          {lines.map((line, index) => (
            <div
              key={lineKey(line)}
              data-json-line
              className="group/line flex min-h-[30px] items-center pr-1.5 transition-colors hover:bg-muted/50"
            >
              <span
                aria-hidden="true"
                className="w-9 shrink-0 select-none pr-2.5 text-right text-xs tabular-nums text-low-emphasis"
              >
                {index + 1}
              </span>
              <div className={cn("flex flex-1 items-center self-stretch", INDENT_CLASSES[line.depth])}>
                {renderLine(line)}
              </div>
            </div>
          ))}
        </div>
      </div>
    </fieldset>
  );
};
