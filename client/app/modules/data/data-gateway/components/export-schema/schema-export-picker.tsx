import { useMemo, useState, type ReactNode } from "react";
import { Loader2, TriangleAlert } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Label } from "@/components/ui-kits/label/label";
import {
  RadioGroup,
  RadioGroupItem,
} from "@/components/ui-kits/radio-group/radio-group";
import { SearchInput } from "@/components/search-input/search-input";
import type { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import {
  addReferencedSchemas,
  compareSchemaNames,
  findMissingReferences,
} from "./schema-references";
import { useExportSchemaList } from "./use-export-schema-list";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

/** Warning lines shown before "and {n} more". */
const MAX_WARNING_LINES = 5;

export type SchemaExportScope = "all" | "selected";

export interface SchemaExportPickerProps {
  projectKey: string;
  /** Changes each time the modal opens, so each session loads the list once. */
  sessionId: number;
  scope: SchemaExportScope;
  onScopeChange: (scope: SchemaExportScope) => void;
  selectedNames: ReadonlySet<string>;
  onSelectedNamesChange: (names: Set<string>) => void;
}

function ReferenceWarning({
  selectedNames,
  schemas,
  onSelectedNamesChange,
}: Readonly<{
  selectedNames: ReadonlySet<string>;
  schemas: readonly ISchemaDetails[];
  onSelectedNamesChange: (names: Set<string>) => void;
}>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const missing = useMemo(
    () => findMissingReferences(selectedNames, schemas),
    [selectedNames, schemas],
  );

  return (
    // Always in the DOM so screen readers announce the warning when it appears.
    <div role="status">
      {missing.length > 0 && (
        <div className="flex flex-col gap-1.5 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2.5">
          <div className="flex items-center gap-2">
            <TriangleAlert className="h-3.5 w-3.5 shrink-0 text-warning-800" aria-hidden="true" />
            <p className="text-xs font-semibold text-warning-800">
              {t("EXPORT_SCHEMA_MODAL.REFERENCED_SCHEMAS_NOT_SELECTED")}
            </p>
          </div>
          <ul className="flex flex-col gap-0.5">
            {missing.slice(0, MAX_WARNING_LINES).map(({ schema, referenced }) => (
              <li key={`${schema}\u0000${referenced}`} className="break-words text-xs text-warning-800">
                {t("EXPORT_SCHEMA_MODAL.SCHEMA_REFERENCES_SCHEMA", { schema, referenced })}
              </li>
            ))}
            {missing.length > MAX_WARNING_LINES && (
              <li className="text-xs text-warning-800">
                {t("EXPORT_SCHEMA_MODAL.AND_N_MORE", { count: missing.length - MAX_WARNING_LINES })}
              </li>
            )}
          </ul>
          <div>
            <Button
              type="button"
              size="sm"
              variant="ghost"
              className="border border-border/40"
              onClick={() => onSelectedNamesChange(addReferencedSchemas(selectedNames, schemas))}
            >
              {t("EXPORT_SCHEMA_MODAL.ADD_REFERENCED_SCHEMAS")}
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}

function SchemaList({
  schemas,
  isLoading,
  isError,
  onRetry,
  selectedNames,
  onSelectedNamesChange,
}: Readonly<{
  schemas: readonly ISchemaDetails[] | undefined;
  isLoading: boolean;
  isError: boolean;
  onRetry: () => void;
  selectedNames: ReadonlySet<string>;
  onSelectedNamesChange: (names: Set<string>) => void;
}>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [search, setSearch] = useState("");

  const visible = useMemo(() => {
    const needle = search.trim().toLowerCase();
    const sorted = [...(schemas ?? [])].sort((a, b) => compareSchemaNames(a.schemaName, b.schemaName));
    return needle ? sorted.filter((s) => s.schemaName.toLowerCase().includes(needle)) : sorted;
  }, [schemas, search]);

  const toggle = (name: string, checked: boolean) => {
    const next = new Set(selectedNames);
    if (checked) next.add(name);
    else next.delete(name);
    onSelectedNamesChange(next);
  };

  let body: ReactNode;
  if (isError) {
    body = (
      <div className="flex flex-col items-start gap-2 p-3">
        <p className="text-xs text-destructive">{t("EXPORT_SCHEMA_MODAL.SCHEMA_LIST_FAILED")}</p>
        <Button type="button" size="sm" variant="ghost" className="border border-border/40" onClick={onRetry}>
          {t("common:RETRY")}
        </Button>
      </div>
    );
  } else if (isLoading || !schemas) {
    body = (
      <div className="flex items-center gap-2 p-3 text-xs text-muted-foreground/60">
        <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
        {t("common:LOADING")}
      </div>
    );
  } else if (schemas.length === 0) {
    body = <p className="p-3 text-xs text-muted-foreground/60">{t("EXPORT_SCHEMA_MODAL.NO_SCHEMAS_TO_EXPORT")}</p>;
  } else if (visible.length === 0) {
    body = <p className="p-3 text-xs text-muted-foreground/60">{t("EXPORT_SCHEMA_MODAL.NO_SCHEMAS_MATCH")}</p>;
  } else {
    body = (
      <ul className="flex flex-col">
        {visible.map((schema) => {
          const id = `export-schema-item-${schema.id}`;
          return (
            <li key={schema.id} className="flex items-start gap-3 px-3 py-2">
              <Checkbox
                id={id}
                checked={selectedNames.has(schema.schemaName)}
                onCheckedChange={(checked) => toggle(schema.schemaName, checked === true)}
                className="mt-0.5 shrink-0"
              />
              <Label htmlFor={id} className="min-w-0 cursor-pointer break-words text-sm text-foreground/80">
                {schema.schemaName}
              </Label>
            </li>
          );
        })}
      </ul>
    );
  }

  return (
    <div className="flex flex-col gap-2">
      <SearchInput
        value={search}
        onSearch={setSearch}
        placeholder={t("EXPORT_SCHEMA_MODAL.SEARCH_SCHEMAS")}
        isVisible
        setIsVisible={() => undefined}
      />
      <div className="max-h-60 overflow-y-auto rounded-sm border border-border/30">{body}</div>
      <p className="text-xs text-muted-foreground/60">
        {t("EXPORT_SCHEMA_MODAL.N_SELECTED", { count: selectedNames.size })}
      </p>
    </div>
  );
}

/** Step 1 of the export modal: all schemas, or a searchable selection with a missing-reference warning. */
export default function SchemaExportPicker({
  projectKey,
  sessionId,
  scope,
  onScopeChange,
  selectedNames,
  onSelectedNamesChange,
}: Readonly<SchemaExportPickerProps>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const isSelected = scope === "selected";
  const { data: schemas, isPending, isError, refetch } = useExportSchemaList(
    projectKey,
    sessionId,
    isSelected,
  );

  return (
    <div className="flex flex-col gap-3">
      <RadioGroup
        value={scope}
        onValueChange={(value) => onScopeChange(value as SchemaExportScope)}
        className="space-y-2"
      >
        <div className="flex items-center gap-2">
          <RadioGroupItem value="all" id="export-scope-all" />
          <Label htmlFor="export-scope-all" className="cursor-pointer text-sm text-foreground/80">
            {t("EXPORT_SCHEMA_MODAL.ALL_SCHEMAS")}
          </Label>
        </div>
        <div className="flex items-center gap-2">
          <RadioGroupItem value="selected" id="export-scope-selected" />
          <Label htmlFor="export-scope-selected" className="cursor-pointer text-sm text-foreground/80">
            {t("EXPORT_SCHEMA_MODAL.SELECTED_SCHEMAS")}
          </Label>
        </div>
      </RadioGroup>

      {isSelected && (
        <>
          <SchemaList
            schemas={schemas}
            isLoading={isPending}
            isError={isError}
            onRetry={() => void refetch()}
            selectedNames={selectedNames}
            onSelectedNamesChange={onSelectedNamesChange}
          />
          {schemas && (
            <ReferenceWarning
              selectedNames={selectedNames}
              schemas={schemas}
              onSelectedNamesChange={onSelectedNamesChange}
            />
          )}
        </>
      )}
    </div>
  );
}
