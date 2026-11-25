"use client";

import { Button } from "@/components/ui-kits/button/button";
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { Input } from "@/components/ui-kits/input/input";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { Select, SelectContent, SelectItem, SelectTrigger } from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { AlertTriangle, Check, ChevronsUpDown, Plus, SquarePlus, X } from "lucide-react";
import { Fragment, useState } from "react";

import {
  DEFAULT_POLICY_REFERENCE_I18N,
  LIST_OPERATORS,
  NO_VALUE_OPERATORS,
  POLICY_REFERENCE_DEFAULT_FIELD,
  POLICY_REFERENCE_MAX_DEPTH,
  REFERENCE_LOGIC,
  REFERENCE_SOURCE,
  WHERE_OPERATORS,
  allowedTargets,
  authValuesFor,
  compatibleTargetFields,
  hasWhereConditions,
  isEmptyGroup,
  newWhereGroup,
  newWhereRule,
  targetFieldOptions,
  whereFieldKind,
  whereFields,
  whereOperatorKey,
  whereStaticValue,
  type PolicyReference,
  type PolicyReferenceGroup,
  type PolicyReferenceI18nModule,
  type PolicyReferenceRule,
  type PolicyReferenceTargetField,
  type PolicyReferenceTargetSchema,
} from "@/components/policy-reference/policy-reference.model";
import { summarizeWhere } from "@/components/policy-reference/policy-reference-summary";

type Translate = ReturnType<typeof useT>["t"];

const K = "POLICY_REFERENCE";
const LABEL_CLASS = "text-[11px] font-medium uppercase tracking-widest text-muted-foreground";
const CONTROL_CLASS = "h-8 rounded-md border-border/60 bg-background text-[12px]";
/** A filter on another schema is teal, as validation's WHERE box (condition-editor `CONDITION_TONE.filter`). */
const WHERE_TAG = "bg-[#0A1F1E] text-[#5FD4C4]";
const WHERE_BORDER = "border-[#5FD4C4]/30";

function Warning({ children }: Readonly<{ children: string }>) {
  return (
    <p role="alert" className="flex items-start gap-1.5 text-[11px] leading-relaxed text-warning-800 dark:text-warning-500">
      <AlertTriangle className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
      <span>{children}</span>
    </p>
  );
}

function TargetItem({
  schema,
  selected,
  systemLabel,
  onSelect,
}: Readonly<{ schema: PolicyReferenceTargetSchema; selected: boolean; systemLabel: string; onSelect: () => void }>) {
  return (
    <CommandItem value={schema.schemaName} keywords={schema.description ? [schema.description] : undefined} onSelect={onSelect} className="items-start">
      <Check className={cn("mr-1.5 mt-0.5 h-3.5 w-3.5 shrink-0", selected ? "opacity-100" : "opacity-0")} />
      <span className="flex min-w-0 flex-1 flex-col">
        <span className="flex items-center gap-1.5">
          <span className="truncate">{schema.schemaName}</span>
          {schema.isSystemEntity && (
            <span className="shrink-0 rounded bg-muted px-1 py-px text-[9px] font-semibold uppercase tracking-wide text-muted-foreground">{systemLabel}</span>
          )}
        </span>
        {schema.description && <span className="truncate text-[11px] text-muted-foreground">{schema.description}</span>}
      </span>
    </CommandItem>
  );
}

/** The schema a lookup looks into: the tenant's Entities, then the system entities open to it (section 9). */
function TargetSchemaPicker({
  schemaName,
  missing,
  missingMessage,
  loading,
  groups,
  t,
  onPick,
  onSearch,
}: Readonly<{
  schemaName: string;
  missing: boolean;
  missingMessage: string;
  loading: boolean;
  groups: { heading: string; schemas: PolicyReferenceTargetSchema[] }[];
  t: Translate;
  onPick: (schema: PolicyReferenceTargetSchema) => void;
  onSearch?: (keyword: string) => void;
}>) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState("");
  const changeSearch = (text: string) => {
    setSearch(text);
    onSearch?.(text);
  };
  const changeOpen = (next: boolean) => {
    setOpen(next);
    if (!next && search) changeSearch("");
  };
  return (
    <div className="flex flex-col gap-1.5">
      <span className={LABEL_CLASS}>{t(`${K}.LOOK_INTO`)}</span>
      <Popover open={open} onOpenChange={changeOpen}>
        <PopoverTrigger asChild>
          <Button
            type="button"
            variant="outline"
            role="combobox"
            aria-expanded={open}
            aria-label={t(`${K}.TARGET_SCHEMA`)}
            className="h-9 w-full justify-between font-normal hover:bg-transparent"
          >
            <span className={cn("truncate", !schemaName && "text-muted-foreground", missing && "text-muted-foreground line-through")}>
              {schemaName || t(`${K}.SELECT_A_SCHEMA`)}
            </span>
            <ChevronsUpDown className="ml-2 h-4 w-4 shrink-0 opacity-50" />
          </Button>
        </PopoverTrigger>
        <PopoverContent className="w-(--radix-popover-trigger-width) min-w-0 p-0" align="start">
          <Command>
            <CommandInput placeholder={t(`${K}.SEARCH_SCHEMAS`)} value={search} onValueChange={changeSearch} />
            <CommandList className="max-h-[280px]">
              <CommandEmpty>{loading ? t(`${K}.LOADING`) : t(`${K}.NO_SCHEMA_FOUND`)}</CommandEmpty>
              {groups.map((group) => (
                <CommandGroup key={group.heading} heading={`${group.heading} · ${group.schemas.length}`}>
                  {group.schemas.map((schema) => (
                    <TargetItem
                      key={`${schema.isSystemEntity}-${schema.schemaName}`}
                      schema={schema}
                      selected={schema.schemaName === schemaName}
                      systemLabel={t(`${K}.SYSTEM`)}
                      onSelect={() => {
                        onPick(schema);
                        changeOpen(false);
                      }}
                    />
                  ))}
                </CommandGroup>
              ))}
            </CommandList>
          </Command>
        </PopoverContent>
      </Popover>
      {missing && <Warning>{missingMessage}</Warning>}
    </div>
  );
}

/** The target's field the rule's value must be among: every field listed, only type-compatible single values enabled (PD2). */
function TargetFieldPicker({
  target,
  schemaName,
  fieldName,
  leftFieldType,
  t,
  onPick,
}: Readonly<{
  target: PolicyReferenceTargetSchema | undefined;
  schemaName: string;
  fieldName: string;
  leftFieldType: string;
  t: Translate;
  onPick: (fieldName: string) => void;
}>) {
  const options = target ? targetFieldOptions(target, leftFieldType) : [{ name: fieldName || POLICY_REFERENCE_DEFAULT_FIELD, enabled: true }];
  const chosen = options.find((o) => o.name === fieldName);
  const missing = !!target && !!fieldName && !chosen;
  const incompatible = !!target && !!chosen && !chosen.enabled;
  const noneFits = !!target && !options.some((o) => o.enabled);

  return (
    <div className="flex flex-col gap-1.5">
      <span className={LABEL_CLASS}>{t(`${K}.MATCHING`)}</span>
      <Select value={fieldName || undefined} onValueChange={onPick}>
        <SelectTrigger className="h-9 w-full" aria-label={t(`${K}.TARGET_FIELD`)}>
          <span className={cn("truncate", !fieldName && "text-muted-foreground", (missing || incompatible) && "text-muted-foreground line-through")}>
            {fieldName || t(`${K}.SELECT_A_FIELD`)}
          </span>
        </SelectTrigger>
        <SelectContent>
          {options.map((option) => (
            <SelectItem key={option.name} value={option.name} disabled={!option.enabled}>
              {option.name}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      {missing && <Warning>{t(`${K}.FIELD_MISSING`, { field: fieldName, schema: schemaName })}</Warning>}
      {incompatible && <Warning>{t(`${K}.FIELD_INCOMPATIBLE`, { field: fieldName, schema: schemaName })}</Warning>}
      {noneFits && !missing && !incompatible && <p className="text-xs text-rose-500">{t(`${K}.NO_MATCHING_FIELD`, { schema: schemaName })}</p>}
    </div>
  );
}

/** All match / Any matches for one group of the WHERE box. */
function CombineSwitch({ operator, t, onChange }: Readonly<{ operator: number; t: Translate; onChange: (operator: number) => void }>) {
  const options = [
    { value: REFERENCE_LOGIC.AND, label: t(`${K}.ALL_MATCH`) },
    { value: REFERENCE_LOGIC.OR, label: t(`${K}.ANY_MATCHES`) },
  ];
  return (
    <fieldset aria-label={t(`${K}.HOW_CONDITIONS_COMBINE`)} className="m-0 flex w-fit min-w-0 items-center gap-0.5 rounded-md border border-border/40 bg-background p-0.5">
      {options.map((option) => {
        const selected = operator === option.value;
        return (
          <button
            key={option.value}
            type="button"
            aria-pressed={selected}
            onClick={() => onChange(option.value)}
            className={cn(
              "rounded-sm px-2 py-0.5 text-[10.5px] font-semibold transition-colors",
              selected ? "bg-primary/15 text-primary" : "text-muted-foreground hover:text-foreground",
            )}
          >
            {option.label}
          </button>
        );
      })}
    </fieldset>
  );
}

/** A condition with its right side fitted to a new field or operator: a current-user value only where one fits. */
function fitRule(rule: PolicyReferenceRule, field: PolicyReferenceTargetField | undefined): PolicyReferenceRule {
  const kind = whereFieldKind(field);
  const operators = WHERE_OPERATORS[kind];
  const operator = operators.includes(rule.operator) ? rule.operator : operators[0];
  if (NO_VALUE_OPERATORS.includes(operator)) {
    return { ...rule, operator, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", rightOperands: [], staticValue: null };
  }
  // A record field on the right isn't allowed here; it stays as stored, flagged, until the admin picks a value.
  if (rule.rightSource === REFERENCE_SOURCE.SCHEMA_FIELD) return { ...rule, operator };
  const auths = authValuesFor(kind, operator);
  if (rule.rightSource === REFERENCE_SOURCE.AUTH) {
    const fits = auths.some((a) => a.value.toLowerCase() === rule.rightOperand.toLowerCase());
    if (fits) return { ...rule, operator };
    return auths.length > 0
      ? { ...rule, operator, rightOperand: auths[0].value }
      : { ...rule, operator, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", staticValue: null };
  }
  // A list typed for In / Not in means nothing to one value and the other way round, as in the access editor.
  const listChanged = LIST_OPERATORS.includes(operator) !== LIST_OPERATORS.includes(rule.operator);
  return listChanged ? { ...rule, operator, staticValue: whereStaticValue(operator, "") } : { ...rule, operator };
}

function WhereRow({
  rule,
  fields,
  schemaName,
  t,
  onChange,
  onRemove,
}: Readonly<{
  rule: PolicyReferenceRule;
  fields: PolicyReferenceTargetField[];
  schemaName: string;
  t: Translate;
  onChange: (rule: PolicyReferenceRule) => void;
  onRemove: () => void;
}>) {
  const field = fields.find((f) => f.name === rule.leftOperand);
  const missing = !!rule.leftOperand && !field;
  const kind = whereFieldKind(field);
  const operators = WHERE_OPERATORS[kind];
  const needsValue = !NO_VALUE_OPERATORS.includes(rule.operator);
  const auths = authValuesFor(kind, rule.operator);
  const isAuth = rule.rightSource === REFERENCE_SOURCE.AUTH;
  /** Legacy or hand-made data: the right side is a field of the record, which the server refuses in a WHERE box. */
  const isRecordField = rule.rightSource === REFERENCE_SOURCE.SCHEMA_FIELD;
  const isList = LIST_OPERATORS.includes(rule.operator);
  const staticText = Array.isArray(rule.staticValue) ? rule.staticValue.join(", ") : (rule.staticValue ?? "");
  const operatorLabel = (operator: number) => t(`${K}.${whereOperatorKey(kind, operator)}`);
  /** Stored data: a current-user value with an operator that doesn't take one here (Contains on a list). */
  const authNotOffered = needsValue && isAuth && auths.length === 0;

  return (
    <div className={cn("flex flex-col gap-1.5 rounded-md border bg-background/60 p-2", isRecordField ? "border-destructive/60" : "border-border/50")}>
      <div className="flex items-center gap-1.5">
        <Select value={rule.leftOperand || undefined} onValueChange={(name) => onChange(fitRule({ ...rule, leftOperand: name }, fields.find((f) => f.name === name)))}>
          <SelectTrigger className={cn(CONTROL_CLASS, "min-w-0 flex-1")} aria-label={t(`${K}.WHERE_FIELD`)}>
            <span className={cn("truncate", missing && "text-muted-foreground line-through")}>{rule.leftOperand}</span>
          </SelectTrigger>
          <SelectContent>
            {fields.map((f) => (
              <SelectItem key={f.name} value={f.name}>
                {f.name}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Select value={String(rule.operator)} onValueChange={(value) => onChange(fitRule({ ...rule, operator: Number(value) }, field))}>
          <SelectTrigger className={cn(CONTROL_CLASS, "w-[150px] shrink-0")} aria-label={t(`${K}.WHERE_OPERATOR`)}>
            <span className="truncate">{operatorLabel(rule.operator)}</span>
          </SelectTrigger>
          <SelectContent>
            {operators.map((operator) => (
              <SelectItem key={operator} value={String(operator)}>
                {operatorLabel(operator)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Button
          type="button"
          variant="ghost"
          size="icon"
          className="h-7 w-7 shrink-0 text-muted-foreground hover:text-rose-500"
          aria-label={t(`${K}.REMOVE_CONDITION`)}
          onClick={onRemove}
        >
          <X className="h-3.5 w-3.5" />
        </Button>
      </div>

      {needsValue && (auths.length > 0 || isRecordField) && (
        <fieldset aria-label={t(`${K}.COMPARE_WITH`)} className="m-0 flex w-fit min-w-0 gap-0.5 rounded-md border border-border/50 p-0.5 text-[10.5px]">
          {[
            { auth: false, label: t(`${K}.FIXED_VALUE`) },
            ...(auths.length > 0 ? [{ auth: true, label: t(`${K}.CURRENT_USER`) }] : []),
          ].map((mode) => (
            <button
              key={mode.label}
              type="button"
              aria-pressed={!isRecordField && isAuth === mode.auth}
              onClick={() =>
                onChange(
                  mode.auth
                    ? { ...rule, rightSource: REFERENCE_SOURCE.AUTH, rightOperand: auths[0].value, rightOperands: [], staticValue: null }
                    : { ...rule, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", rightOperands: [], staticValue: whereStaticValue(rule.operator, "") },
                )
              }
              className={cn("rounded px-2 py-0.5", !isRecordField && isAuth === mode.auth ? "bg-primary/10 text-primary" : "text-muted-foreground hover:text-foreground")}
            >
              {mode.label}
            </button>
          ))}
        </fieldset>
      )}

      {needsValue && isAuth && auths.length > 0 && (
        <fieldset aria-label={t(`${K}.CURRENT_USER_VALUE`)} className="m-0 flex min-w-0 flex-wrap gap-1">
          {auths.map((auth) => {
            const on = auth.value.toLowerCase() === rule.rightOperand.toLowerCase();
            return (
              <button
                key={auth.value}
                type="button"
                aria-pressed={on}
                onClick={() => onChange({ ...rule, rightOperand: auth.value })}
                className={cn(
                  "h-7 rounded-md border px-2 text-[11.5px] font-semibold transition-colors focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                  on ? "border-primary/50 bg-primary/10 text-primary" : "border-border/60 bg-background text-foreground/80 hover:border-primary/30",
                )}
              >
                {auth.label}
              </button>
            );
          })}
        </fieldset>
      )}

      {needsValue && !isRecordField && (!isAuth || auths.length === 0) && (
        <Input
          aria-label={t(`${K}.VALUE`)}
          inputMode={kind === "number" ? "decimal" : undefined}
          placeholder={isList ? t(`${K}.LIST_PLACEHOLDER`) : t(`${K}.VALUE_PLACEHOLDER`)}
          value={staticText}
          onChange={(e) =>
            onChange({ ...rule, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", rightOperands: [], staticValue: whereStaticValue(rule.operator, e.target.value) })
          }
          className={cn(CONTROL_CLASS, "font-mono")}
        />
      )}
      {!needsValue && <span className="text-[11px] text-muted-foreground">{t(`${K}.NO_VALUE_NEEDED`)}</span>}

      {needsValue && isRecordField && <Warning>{t(`${K}.RECORD_FIELD_NOT_ALLOWED`)}</Warning>}
      {authNotOffered && kind === "list" && <Warning>{t(`${K}.USE_INCLUDES`)}</Warning>}
      {missing && <Warning>{t(`${K}.WHERE_FIELD_MISSING`, { field: rule.leftOperand, schema: schemaName })}</Warning>}
    </div>
  );
}

/**
 * One group of the WHERE box: its own All / Any, its conditions, then its groups, nested at most
 * `POLICY_REFERENCE_MAX_DEPTH` levels. Each condition compares a field of the target with a fixed value or a value
 * of the current user, never a field of the record (P3).
 */
function WhereGroup({
  group,
  depth,
  fields,
  schemaName,
  t,
  onChange,
}: Readonly<{
  group: PolicyReferenceGroup;
  depth: number;
  fields: PolicyReferenceTargetField[];
  schemaName: string;
  t: Translate;
  onChange: (group: PolicyReferenceGroup) => void;
}>) {
  const rules = group.rules ?? [];
  const nested = group.nestedGroups ?? [];
  const joiner = t(group.logicalOperator === REFERENCE_LOGIC.OR ? `${K}.JOIN_OR` : `${K}.JOIN_AND`);
  const firstField = fields.find((f) => f.name !== POLICY_REFERENCE_DEFAULT_FIELD)?.name ?? POLICY_REFERENCE_DEFAULT_FIELD;
  const items = [
    ...rules.map((rule, index) => ({ kind: "rule" as const, rule, index })),
    ...nested.map((child, index) => ({ kind: "group" as const, child, index })),
  ];

  return (
    <div className="flex flex-col gap-2">
      {items.length > 0 && <CombineSwitch operator={group.logicalOperator} t={t} onChange={(logicalOperator) => onChange({ ...group, logicalOperator })} />}
      {depth > 1 && items.length === 0 && (
        <p role="alert" className="rounded-md border border-dashed border-destructive/40 px-3 py-2 text-[11px] text-destructive">
          {t(`${K}.EMPTY_GROUP`)}
        </p>
      )}
      {items.map((item, position) => (
        <Fragment key={`${item.kind}-${item.index}`}>
          {position > 0 && <span className="pl-1 text-[10.5px] font-semibold uppercase tracking-wide text-muted-foreground">{joiner}</span>}
          {item.kind === "rule" ? (
            <WhereRow
              rule={item.rule}
              fields={fields}
              schemaName={schemaName}
              t={t}
              onChange={(next) => onChange({ ...group, rules: rules.map((r, i) => (i === item.index ? next : r)) })}
              onRemove={() => onChange({ ...group, rules: rules.filter((_, i) => i !== item.index) })}
            />
          ) : (
            <div role="group" aria-label={t(`${K}.WHERE_GROUP`)} className={cn("rounded-lg border p-2.5", depth >= 2 ? "border-border/70 bg-muted/25" : "border-border/50 bg-muted/10")}>
              <div className="mb-2 flex items-center">
                <span className="text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">{t(`${K}.GROUP`)}</span>
                <div className="flex-1" />
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  aria-label={t(`${K}.REMOVE_GROUP`)}
                  className="h-6 w-6 shrink-0 rounded-md text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
                  onClick={() => onChange({ ...group, nestedGroups: nested.filter((_, i) => i !== item.index) })}
                >
                  <X className="h-3.5 w-3.5" strokeWidth={2.25} />
                </Button>
              </div>
              <WhereGroup
                group={item.child}
                depth={depth + 1}
                fields={fields}
                schemaName={schemaName}
                t={t}
                onChange={(next) =>
                  onChange({
                    ...group,
                    // A group whose last condition was removed goes with it, so no empty group is left to save.
                    nestedGroups: isEmptyGroup(next) ? nested.filter((_, i) => i !== item.index) : nested.map((g, i) => (i === item.index ? next : g)),
                  })
                }
              />
            </div>
          )}
        </Fragment>
      ))}
      <div className="flex flex-wrap gap-1.5">
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="h-7 w-fit gap-1 border-dashed text-[11.5px]"
          onClick={() => onChange({ ...group, rules: [...rules, newWhereRule(firstField)] })}
        >
          <Plus className="h-3 w-3" />
          {t(`${K}.ADD_CONDITION`)}
        </Button>
        {depth < POLICY_REFERENCE_MAX_DEPTH && (
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 w-fit gap-1 border-dashed text-[11.5px]"
            onClick={() => onChange({ ...group, nestedGroups: [...nested, newWhereGroup(firstField)] })}
          >
            <SquarePlus className="h-3 w-3" />
            {t(`${K}.ADD_GROUP`)}
          </Button>
        )}
      </div>
    </div>
  );
}

export interface PolicyReferenceConditionProps {
  value: PolicyReference | undefined;
  /** Type of the record's field on the rule's left, e.g. String or Int. */
  leftFieldType: string;
  /** Every schema the reference-targets API offers; undefined while it loads (nothing is flagged missing then). */
  schemas: readonly PolicyReferenceTargetSchema[] | undefined;
  /** The policy is on a system schema: only system entities may be looked into. */
  isSystemPolicy: boolean;
  onChange: (reference: PolicyReference) => void;
  /** The editor's i18n namespace; both carry the `POLICY_REFERENCE.*` keys. */
  i18nModule?: PolicyReferenceI18nModule;
  /**
   * Called with the target picker's search text as it is typed ("" when it closes). `schemas` may hold only the
   * first schemas of each group: the editor searches the server with it and adds what it finds to `schemas`.
   */
  onTargetSearch?: (keyword: string) => void;
}

/**
 * The right side of an "exists in another schema" rule: the schema looked into, its matching field and the WHERE
 * box narrowing which of its rows count (design section 10). A target, field or WHERE field that no longer exists
 * is struck through with a warning (PD6).
 */
export function PolicyReferenceCondition({
  value,
  leftFieldType,
  schemas,
  isSystemPolicy,
  onChange,
  i18nModule = DEFAULT_POLICY_REFERENCE_I18N,
  onTargetSearch,
}: Readonly<PolicyReferenceConditionProps>) {
  const { t } = useT(i18nModule);
  const loading = schemas === undefined;
  const { entities, systemEntities } = allowedTargets(schemas ?? [], isSystemPolicy);
  const groups = [
    { heading: t(`${K}.YOUR_ENTITIES`), schemas: entities },
    { heading: t(`${K}.SYSTEM_ENTITIES`), schemas: systemEntities },
  ].filter((group) => group.schemas.length > 0);
  const schemaName = value?.schemaName ?? "";
  const fieldName = value?.fieldName ?? "";
  const target = schemaName ? [...entities, ...systemEntities].find((s) => s.schemaName === schemaName) : undefined;
  const targetMissing = !loading && !!schemaName && !target;
  /** A system schema's policy pointing at a tenant schema that does exist: refused on save (section 9). */
  const tenantTargetOnSystem = targetMissing && isSystemPolicy && (schemas ?? []).some((s) => s.schemaName === schemaName && !s.isSystemEntity);
  const fields = target ? whereFields(target) : [];

  const setFilter = (filter: PolicyReferenceGroup) =>
    onChange(hasWhereConditions(filter) || (filter.nestedGroups ?? []).length > 0 ? { schemaName, fieldName, filter } : { schemaName, fieldName });
  const filter = value?.filter ?? { logicalOperator: REFERENCE_LOGIC.AND, rules: [], nestedGroups: [] };
  const shownField = fieldName || POLICY_REFERENCE_DEFAULT_FIELD;

  return (
    <div className="flex flex-col gap-3">
      <TargetSchemaPicker
        schemaName={schemaName}
        missing={targetMissing}
        missingMessage={tenantTargetOnSystem ? t(`${K}.SYSTEM_POLICY_TENANT_TARGET`) : t(`${K}.TARGET_MISSING`, { schema: schemaName })}
        loading={loading}
        groups={groups}
        t={t}
        onSearch={onTargetSearch}
        onPick={(schema) => {
          if (schema.schemaName === schemaName) return;
          onChange({ schemaName: schema.schemaName, fieldName: compatibleTargetFields(schema, leftFieldType)[0] ?? "" });
        }}
      />

      {schemaName && !targetMissing && (
        <TargetFieldPicker
          target={target}
          schemaName={schemaName}
          fieldName={fieldName}
          leftFieldType={leftFieldType}
          t={t}
          onPick={(next) => onChange({ ...value, schemaName, fieldName: next })}
        />
      )}

      {target && (
        <div role="group" aria-label={t(`${K}.WHERE`)} className={cn("flex flex-col gap-2 rounded-md border bg-background p-2.5", WHERE_BORDER)}>
          <span className={cn("w-fit shrink-0 rounded px-1.5 py-0.5 text-[9.5px] font-bold uppercase tracking-[0.08em]", WHERE_TAG)}>{t(`${K}.WHERE`)}</span>
          <WhereGroup group={filter} depth={1} fields={fields} schemaName={schemaName} t={t} onChange={setFilter} />
          <p className="text-[11px] leading-relaxed text-muted-foreground">
            {hasWhereConditions(value?.filter)
              ? t(`${K}.COLLECTS_WHERE`, { field: shownField, schema: schemaName, where: summarizeWhere(filter, i18nModule) })
              : t(`${K}.COLLECTS_ALL`, { field: shownField, schema: schemaName })}
          </p>
        </div>
      )}
    </div>
  );
}
