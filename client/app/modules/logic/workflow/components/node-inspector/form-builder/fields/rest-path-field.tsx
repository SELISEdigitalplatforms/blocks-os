"use client";

import { useEffect, useId, useMemo, useRef, useState, type ClipboardEvent } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { FieldProps } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { ExpressionHighlighter } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter";
import {
  pickerTarget,
  showsVariablePicker,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/secret-picker";
import {
  checkNodeRestPath,
  REST_QUERY_PARAMS_KEY,
  restPathSuggestions,
  splitPastedRestPath,
  type NodeRestPathProblem,
} from "@/modules/logic/workflow/utils/data-action-mode";

const PROBLEM_KEYS: Record<NodeRestPathProblem, string> = {
  "not-relative": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_NOT_RELATIVE",
  backslash: "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_BACKSLASH",
  "control-or-space": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_CONTROL_OR_SPACE",
  "query-or-fragment": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_QUERY_OR_FRAGMENT",
  "double-slash": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_DOUBLE_SLASH",
  "dot-segment": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_DOT_SEGMENT",
  "bad-escape": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_BAD_ESCAPE",
  scheme: "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_SCHEME",
  "escapes-base": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_ESCAPES_BASE",
  "item-id": "NODE_SCHEMA_ACTION_DATA_ACTION_V1.PATH_REFUSAL_ITEM_ID",
};

/**
 * The Data Action node's REST path: a text input with entity-route suggestions and the Data REST playground's path
 * check, shown as you type (display only; saving is not blocked). Its value is a patch of parameter keys, routed like
 * `json-fields`: typing writes the path; pasting a request line with `?…` writes the path and merges the pasted
 * parameters into Query Parameters in one change.
 */
export const RestPathField = ({
  field,
  value,
  onChange,
  data,
  config,
  readOnly,
  variablePicker,
}: FieldProps<unknown>) => {
  const { t } = useT("logic.workflow.nodes.schemas");
  const listId = useId();
  const errorId = useId();
  const path = typeof value === "string" ? value : "";
  const locked = readOnly || field.disabled === true;

  // Entity names load once per mount; while loading or on failure there are no suggestions and no error.
  const [entityNames, setEntityNames] = useState<string[]>([]);
  const firstRender = useRef({ field, data, config });
  useEffect(() => {
    const { field: initialField, data: initialData, config: initialConfig } = firstRender.current;
    if (typeof initialField.options !== "function") return;
    let active = true;
    initialField
      .options(initialData, initialConfig)
      .then((options) => {
        if (active) setEntityNames(options.map((option) => String(option.value)));
      })
      .catch(() => {
        // Suggestions are optional: typing still works.
      });
    return () => {
      active = false;
    };
  }, []);

  const suggestions = useMemo(() => restPathSuggestions(path, entityNames), [path, entityNames]);
  const problem = checkNodeRestPath(path);
  const writePath = (next: string) => onChange({ [field.key]: next });

  const handlePaste = (event: ClipboardEvent<HTMLInputElement>) => {
    if (locked) return;
    const input = event.currentTarget;
    const start = input.selectionStart ?? path.length;
    const end = input.selectionEnd ?? start;
    const pasted = event.clipboardData.getData("text");
    // Only a pasted "?" splits: one already typed into the path stays, with its error, as the spec asks.
    if (!pasted.includes("?")) return;
    const split = splitPastedRestPath(
      path.slice(0, start) + pasted + path.slice(end),
      data[REST_QUERY_PARAMS_KEY],
    );
    if (!split) return;
    event.preventDefault();
    onChange({ [field.key]: split.path, [REST_QUERY_PARAMS_KEY]: split.params });
  };

  const picker = showsVariablePicker(field, readOnly, variablePicker);

  return (
    <div className="relative flex-1">
      <ExpressionHighlighter
        value={path}
        isMultiline={false}
        disableHighlighting={(field.disabled as boolean) || readOnly}
        variablePicker={picker ? { target: pickerTarget(field), onChange: writePath } : null}
      >
        <Input
          id={field.id}
          type="text"
          value={path}
          list={listId}
          autoComplete="off"
          spellCheck={false}
          onChange={readOnly ? undefined : (event) => writePath(event.target.value)}
          onPaste={handlePaste}
          placeholder={field.placeholder}
          disabled={field.disabled as boolean}
          readOnly={readOnly}
          aria-invalid={problem !== null}
          aria-describedby={problem ? errorId : undefined}
        />
      </ExpressionHighlighter>
      <datalist id={listId}>
        {suggestions.map((suggestion) => (
          <option key={suggestion} value={suggestion} />
        ))}
      </datalist>
      {problem && (
        <p id={errorId} role="alert" className="mt-1 text-xs text-destructive">
          {t(PROBLEM_KEYS[problem])}
        </p>
      )}
    </div>
  );
};
