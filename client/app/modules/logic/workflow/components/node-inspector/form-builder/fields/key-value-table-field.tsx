"use client";

import { useState } from "react";
import { Plus, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { FieldProps } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { ExpressionInputField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/expression-input-field";
import { ExpressionHighlighter } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter";
import { pickerTarget, showsVariablePicker } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/secret-picker";
import { useLockedValue } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/use-locked-value";

interface KeyValuePair {
  key: string;
  value: string;
}

/** Key 2fr · Value 3fr · a narrow remove column. Without the remove column when nothing is editable. */
const GRID_EDITABLE = "grid grid-cols-[minmax(0,2fr)_minmax(0,3fr)_1.5rem]";
const GRID_READONLY = "grid grid-cols-[minmax(0,2fr)_minmax(0,3fr)]";

/** A borderless one-line input that fills its cell; the cell draws the lines and the focus ring. */
const CELL_INPUT =
  "h-9 rounded-none border-0 bg-transparent px-2.5 focus-visible:ring-0 focus-visible:ring-offset-0 disabled:opacity-100";
/** The highlighter's wrapper is opaque and rounded by default; in a cell it must show the row through. */
const CELL_WRAPPER = "rounded-none bg-transparent";
const CELL = "relative min-w-0 focus-within:ring-1 focus-within:ring-inset focus-within:ring-primary";
const DROP_TARGET = "bg-primary/5 outline-dashed outline-1 -outline-offset-2 outline-primary";

const hasPlainText = (event: React.DragEvent) => Array.from(event.dataTransfer?.types ?? []).includes("text/plain");

/**
 * Key-value pairs as a compact table: a header row, one line per pair, a × to remove a row and a
 * dashed "Add Field" button under the table. Each cell keeps the in-field variable picker and takes
 * a variable dragged from the input panel. Rows set outside the node (`field.locked`) come first,
 * on a grey background, and can't be edited or removed; they are never saved.
 */
export const KeyValueTableField = ({
  field,
  value,
  onChange,
  readOnly,
  data,
  config,
  variablePicker,
}: FieldProps<Record<string, unknown>>) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  const [pairs, setPairs] = useState<KeyValuePair[]>(() =>
    Object.entries(value || {}).map(([key, val]) => ({ key, value: String(val) })),
  );
  /** The cell a variable is being dragged over, e.g. "2-value". */
  const [dropCell, setDropCell] = useState<string | null>(null);

  const { locked } = useLockedValue<Record<string, string>>(field, data, config);
  const lockedPairs = Object.entries(locked ?? {});

  const editable = !readOnly && field.disabled !== true;
  const grid = editable ? GRID_EDITABLE : GRID_READONLY;
  const keyLabel = field.keyLabel || t("KEY_VALUE_TABLE_FIELD.KEY");
  const valueLabel = field.valueLabel || t("KEY_VALUE_TABLE_FIELD.VALUE");
  const addLabel = field.addButtonText || t("KEY_VALUE_TABLE_FIELD.ADD_FIELD");

  const save = (next: KeyValuePair[]) => {
    setPairs(next);
    const result: Record<string, unknown> = {};
    next.forEach((pair) => {
      if (pair.key.trim()) result[pair.key.trim()] = pair.value;
    });
    onChange(result);
  };

  const update = (index: number, patch: Partial<KeyValuePair>) =>
    save(pairs.map((pair, i) => (i === index ? { ...pair, ...patch } : pair)));

  const addRow = () => {
    setPairs([...pairs, { key: "", value: "" }]);
    // Focus the new row's key once it has rendered.
    setTimeout(() => document.getElementById(`${field.id}-key-${pairs.length}`)?.focus(), 0);
  };

  /** Highlights a cell while a variable from the input panel is dragged over it. The drop itself is the input's own. */
  const dropProps = (cell: string) =>
    editable
      ? {
          onDragEnter: (event: React.DragEvent) => hasPlainText(event) && setDropCell(cell),
          onDragOver: (event: React.DragEvent) => hasPlainText(event) && dropCell !== cell && setDropCell(cell),
          onDragLeave: (event: React.DragEvent) => {
            if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setDropCell(null);
          },
          onDrop: () => setDropCell(null),
        }
      : {};

  const addButton = editable && (
    <Button
      type="button"
      variant="ghost"
      size="xs"
      className="h-8 w-fit gap-1.5 border border-dashed border-input px-3 text-primary hover:border-primary hover:text-primary"
      onClick={addRow}
    >
      <Plus className="h-3.5 w-3.5" />
      {addLabel}
    </Button>
  );

  if (!pairs.length && !lockedPairs.length) {
    return (
      <div className="flex w-full flex-col items-center gap-2 rounded-md border border-dashed border-input px-4 py-4 text-sm text-muted-foreground">
        {t("KEY_VALUE_TABLE_FIELD.NO_ENTRIES")}
        {addButton}
      </div>
    );
  }

  return (
    <div className="flex flex-col items-start gap-2">
      <div className="w-full divide-y divide-border rounded-md border border-input bg-background">
        <div className={cn(grid, "h-7 items-center rounded-t-md bg-muted/50 text-xs text-muted-foreground")}>
          <span className="truncate px-2.5">{keyLabel}</span>
          <span className="truncate self-stretch border-l border-border px-2.5 leading-7">{valueLabel}</span>
        </div>

        {lockedPairs.map(([key, lockedValue], index) => (
          <div
            key={`locked-${key}`}
            className={cn(grid, "bg-muted/30 last:rounded-b-md")}
            title={t("KEY_VALUE_TABLE_FIELD.SET_OUTSIDE_THE_NODE")}
          >
            <div className="min-w-0">
              <Input
                id={`${field.id}-locked-key-${index}`}
                value={key}
                aria-label={`${keyLabel} ${index + 1}`}
                disabled
                readOnly
                className={cn(CELL_INPUT, "cursor-not-allowed text-muted-foreground")}
              />
            </div>
            <div className="min-w-0 border-l border-border">
              <Input
                id={`${field.id}-locked-val-${index}`}
                value={lockedValue}
                aria-label={`${valueLabel} ${index + 1}`}
                disabled
                readOnly
                className={cn(CELL_INPUT, "cursor-not-allowed text-muted-foreground")}
              />
            </div>
            {editable && <span aria-hidden="true" />}
          </div>
        ))}

        {pairs.map((pair, index) => (
          <div key={index} className={cn(grid, "group/row")}>
            <div className={cn(CELL, dropCell === `${index}-key` && DROP_TARGET)} {...dropProps(`${index}-key`)}>
              <ExpressionHighlighter
                value={pair.key}
                isMultiline={false}
                wrapperClassName={CELL_WRAPPER}
                variablePicker={
                  showsVariablePicker(field, readOnly, variablePicker)
                    ? {
                        target: pickerTarget(field, t("KEY_VALUE_TABLE_FIELD.ROW_KEY", { value: index + 1 })),
                        onChange: (next) => update(index, { key: next }),
                      }
                    : null
                }
              >
                <Input
                  id={`${field.id}-key-${index}`}
                  value={pair.key}
                  placeholder={keyLabel}
                  aria-label={`${keyLabel} ${index + 1}`}
                  onChange={(event) => update(index, { key: event.target.value })}
                  readOnly={readOnly}
                  disabled={field.disabled === true}
                  className={CELL_INPUT}
                />
              </ExpressionHighlighter>
            </div>

            <div
              className={cn(CELL, "border-l border-border", dropCell === `${index}-value` && DROP_TARGET)}
              {...dropProps(`${index}-value`)}
            >
              <ExpressionInputField
                placeholder={valueLabel}
                value={pair.value}
                onChange={(next) => update(index, { value: next })}
                readOnly={readOnly}
                data={data}
                config={config}
                field={{ ...field, id: `${field.id}-val-${index}` }}
                pickerLabel={t("KEY_VALUE_TABLE_FIELD.ROW_VALUE", { value: index + 1 })}
                variablePicker={variablePicker}
                className={CELL_INPUT}
                wrapperClassName={CELL_WRAPPER}
              />
            </div>

            {editable && (
              <div className="flex items-center justify-center">
                <button
                  type="button"
                  aria-label={t("KEY_VALUE_TABLE_FIELD.REMOVE_ROW", { value: index + 1 })}
                  title={t("KEY_VALUE_TABLE_FIELD.REMOVE")}
                  onClick={() => save(pairs.filter((_, i) => i !== index))}
                  className="flex h-5 w-5 cursor-pointer items-center justify-center rounded-sm text-muted-foreground opacity-40 transition-opacity hover:bg-accent hover:text-destructive focus-visible:opacity-100 focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring group-hover/row:opacity-100 group-focus-within/row:opacity-100"
                >
                  <X className="h-3 w-3" />
                </button>
              </div>
            )}
          </div>
        ))}
      </div>
      {addButton}
    </div>
  );
};
