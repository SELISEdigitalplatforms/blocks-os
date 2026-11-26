"use client";

import { type ClipboardEvent } from "react";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { FieldProps } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { ExpressionHighlighter } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter";
import {
  pickerTarget,
  showsVariablePicker,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/secret-picker";
import {
  REST_PATH_PREFIX,
  REST_QUERY_PARAMS_KEY,
  restPathFromInput,
  restPathInputValue,
  splitPastedRestPath,
} from "@/modules/logic/workflow/utils/data-action-mode";

/**
 * The Data Action node's REST path: a text input after a fixed `/` block (as the webhook URL field shows `https://`).
 * The entity name is typed; no names are loaded or suggested. The path is not checked: whatever is typed is saved.
 * The stored path keeps its leading `/`; the input shows and edits the rest,
 * and leading slashes typed or pasted are dropped. Its value is a patch of parameter keys, routed like `json-fields`:
 * typing writes the path; pasting a request line with `?…` writes the path and merges the pasted parameters into
 * Query Parameters in one change.
 */
export const RestPathField = ({
  field,
  value,
  onChange,
  data,
  readOnly,
  variablePicker,
}: FieldProps<unknown>) => {
  const path = typeof value === "string" ? value : "";
  const shown = restPathInputValue(path);
  const locked = readOnly || field.disabled === true;

  const writePath = (next: string) => onChange({ [field.key]: restPathFromInput(next) });

  const handlePaste = (event: ClipboardEvent<HTMLInputElement>) => {
    if (locked) return;
    const input = event.currentTarget;
    const start = input.selectionStart ?? shown.length;
    const end = input.selectionEnd ?? start;
    const pasted = event.clipboardData.getData("text");
    // Only a pasted "?" splits: one already typed into the path stays in the path.
    if (!pasted.includes("?")) return;
    const split = splitPastedRestPath(
      restPathFromInput(shown.slice(0, start) + pasted + shown.slice(end)),
      data[REST_QUERY_PARAMS_KEY],
    );
    if (!split) return;
    event.preventDefault();
    onChange({ [field.key]: split.path, [REST_QUERY_PARAMS_KEY]: split.params });
  };

  const picker = showsVariablePicker(field, readOnly, variablePicker);

  return (
    <div className="relative flex-1">
      <div
        className={cn(
          "flex h-10 w-full overflow-hidden rounded-md border border-input bg-background ring-offset-background focus-within:ring-2 focus-within:ring-ring focus-within:ring-offset-2",
          field.disabled === true && "cursor-not-allowed opacity-50",
        )}
      >
        <span
          aria-hidden
          className="flex select-none items-center border-r border-input bg-muted px-3 font-mono text-sm text-muted-foreground"
        >
          {REST_PATH_PREFIX}
        </span>
        <div className="min-w-0 flex-1">
          <ExpressionHighlighter
            value={shown}
            isMultiline={false}
            disableHighlighting={(field.disabled as boolean) || readOnly}
            variablePicker={picker ? { target: pickerTarget(field), onChange: writePath } : null}
            wrapperClassName="h-full rounded-none bg-transparent"
          >
            <Input
              id={field.id}
              type="text"
              value={shown}
              autoComplete="off"
              spellCheck={false}
              onChange={readOnly ? undefined : (event) => writePath(event.target.value)}
              onPaste={handlePaste}
              placeholder={field.placeholder}
              disabled={field.disabled as boolean}
              readOnly={readOnly}
              className="h-full rounded-none border-0 focus-visible:ring-0 focus-visible:ring-offset-0 disabled:opacity-100"
            />
          </ExpressionHighlighter>
        </div>
      </div>
    </div>
  );
};
