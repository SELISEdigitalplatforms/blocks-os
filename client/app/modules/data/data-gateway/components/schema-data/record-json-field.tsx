"use client";

import type { OnMount } from "@monaco-editor/react";
import { useEffect, useMemo, useState } from "react";
import {
  PlaygroundMonacoEditor,
  usePlaygroundMonacoTheme,
} from "@/modules/data/data-gateway/components/playground/monaco-editor";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import { fieldSchema } from "@/modules/data/data-gateway/rest/request-templates";

type Monaco = Parameters<OnMount>[1];

const EDITOR_OPTIONS = {
  minimap: { enabled: false },
  fontSize: 13,
  lineNumbers: "off",
  scrollBeyondLastLine: false,
  automaticLayout: true,
  tabSize: 2,
  wordWrap: "on",
  folding: true,
} as const;

let nextInstance = 0;

/** A stable model and schema URI per editor, so the schema's fileMatch names this editor's model only. */
const instanceUris = () => {
  nextInstance += 1;
  const base = `inmemory://data-tab/record-field-${nextInstance}`;
  return { modelUri: `${base}.json`, schemaUri: `${base}.schema.json` };
};

/** Registers (or, with null, removes) this editor's schema, keeping the flags and schemas other editors set. */
function registerSchema(
  monaco: Monaco,
  uris: { modelUri: string; schemaUri: string },
  schema: object | null,
) {
  const defaults = monaco.languages.json.jsonDefaults;
  const others = (defaults.diagnosticsOptions?.schemas ?? []).filter(
    (entry) => entry.uri !== uris.schemaUri,
  );
  defaults.setDiagnosticsOptions({
    ...defaults.diagnosticsOptions,
    validate: true,
    schemas: schema
      ? [...others, { uri: uris.schemaUri, fileMatch: [uris.modelUri], schema }]
      : others,
  });
}

type RecordJsonFieldProps = {
  id: string;
  field: ShapeField;
  value: string;
  onChange: (value: string) => void;
  readOnly: boolean;
  invalid: boolean;
  describedBy?: string;
};

/** A JSON editor for one object, array or GeoJson field, with the field's published JSON Schema registered. */
export function RecordJsonField({
  id,
  field,
  value,
  onChange,
  readOnly,
  invalid,
  describedBy,
}: Readonly<RecordJsonFieldProps>) {
  const theme = usePlaygroundMonacoTheme();
  const [uris] = useState(instanceUris);
  const [monaco, setMonaco] = useState<Monaco | null>(null);
  const schema = useMemo(() => fieldSchema(field), [field]);

  useEffect(() => {
    if (monaco) registerSchema(monaco, uris, schema);
    return () => {
      if (monaco) registerSchema(monaco, uris, null);
    };
  }, [monaco, uris, schema]);

  return (
    <div
      id={id}
      role="group"
      tabIndex={-1}
      aria-labelledby={`${id}-label`}
      aria-describedby={describedBy}
      aria-invalid={invalid || undefined}
      className={`h-40 overflow-hidden rounded-md border ${invalid ? "border-destructive" : "border-border"}`}
    >
      <PlaygroundMonacoEditor
        height="100%"
        language="json"
        path={uris.modelUri}
        theme={theme}
        value={value}
        onChange={(next) => onChange(next ?? "")}
        onMount={(_editor, instance) => setMonaco(instance)}
        options={{ ...EDITOR_OPTIONS, readOnly }}
      />
    </div>
  );
}
