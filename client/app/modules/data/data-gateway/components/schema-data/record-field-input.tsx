"use client";

import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Switch } from "@/components/ui-kits/switch/switch";
import { RecordJsonField } from "@/modules/data/data-gateway/components/schema-data/record-json-field";
import {
  fieldKind,
  jsonExample,
  type FormValue,
} from "@/modules/data/data-gateway/components/schema-data/record-form";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import { useT } from "@seliseblocks/genesis-os/i18n";

type RecordFieldInputProps = {
  /** The input's id; the label, error and JSON editor ids derive from it. */
  id: string;
  field: ShapeField;
  value: FormValue;
  onChange: (value: FormValue) => void;
  error?: string;
  readOnly: boolean;
  /** PII inputs start empty and hide what is typed. */
  isPii: boolean;
};

/** The published type as shown next to the label, e.g. "Int" or "Address[]". */
function typeLabel(field: ShapeField): string {
  return field.isArray ? `${field.type}[]` : field.type;
}

/** One editable field of the edit drawer: label, type, the input for its published type (spec §6.3) and its error. */
export function RecordFieldInput({
  id,
  field,
  value,
  onChange,
  error,
  readOnly,
  isPii,
}: Readonly<RecordFieldInputProps>) {
  const { t } = useT("data.gateway.schema");
  const kind = fieldKind(field);
  const errorId = `${id}-error`;
  // JSON fields show an example of their published shape; the editor also completes keys from it (Ctrl+Space).
  const exampleId = `${id}-example`;
  const describedBy = error ? errorId : undefined;
  const text = typeof value === "string" ? value : "";
  const common = {
    id,
    readOnly,
    "aria-invalid": error ? true : undefined,
    "aria-describedby": describedBy,
  } as const;

  const renderInput = () => {
    if (kind === "json") {
      return (
        <RecordJsonField
          id={id}
          field={field}
          value={text}
          onChange={onChange}
          readOnly={readOnly}
          invalid={!!error}
          describedBy={[exampleId, describedBy].filter(Boolean).join(" ")}
        />
      );
    }
    if (isPii) {
      return (
        <Input
          {...common}
          type="password"
          autoComplete="off"
          placeholder={t("RECORD_FIELD_INPUT.PII_PLACEHOLDER")}
          value={text}
          onChange={(event) => onChange(event.target.value)}
        />
      );
    }
    switch (kind) {
      case "boolean":
        return (
          <Switch
            id={id}
            checked={value === true}
            disabled={readOnly}
            aria-invalid={error ? true : undefined}
            aria-describedby={describedBy}
            onCheckedChange={(checked) => onChange(checked)}
          />
        );
      case "enum":
        return (
          <Select
            value={typeof value === "string" ? value : undefined}
            disabled={readOnly}
            onValueChange={onChange}
          >
            <SelectTrigger {...common}>
              <SelectValue placeholder={t("RECORD_FIELD_INPUT.CHOOSE_A_VALUE")} />
            </SelectTrigger>
            <SelectContent>
              {(field.enumValues ?? []).map((option) => (
                <SelectItem key={option} value={option}>
                  {option}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        );
      case "datetime":
        return (
          <Input
            {...common}
            type="datetime-local"
            step="1"
            value={text}
            onChange={(event) => onChange(event.target.value)}
          />
        );
      case "int":
      case "float":
        return (
          <Input
            {...common}
            type="text"
            inputMode={kind === "int" ? "numeric" : "decimal"}
            value={text}
            onChange={(event) => onChange(event.target.value)}
          />
        );
      default:
        return (
          <Input
            {...common}
            type="text"
            value={text}
            onChange={(event) => onChange(event.target.value)}
          />
        );
    }
  };

  return (
    <div className="flex flex-col gap-1.5">
      <label
        id={`${id}-label`}
        htmlFor={kind === "json" ? undefined : id}
        className="flex flex-wrap items-baseline justify-between gap-x-2 text-xs font-medium text-muted-foreground"
      >
        <span className="break-all">{field.name}</span>
        <span className="font-mono font-normal">
          {typeLabel(field)}
          {kind === "datetime" && ` · ${t("RECORD_FIELD_INPUT.UTC")}`}
        </span>
      </label>
      {renderInput()}
      {kind === "json" && (
        <p id={exampleId} className="break-all text-xs text-muted-foreground">
          {t("RECORD_FIELD_INPUT.EXAMPLE")} <code className="font-mono">{jsonExample(field)}</code>
        </p>
      )}
      {error && (
        <p id={errorId} className="text-xs text-destructive">
          {error}
        </p>
      )}
    </div>
  );
}
