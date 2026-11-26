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
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { AlertTriangle, Check, Database, Plus, SquarePlus, X } from "lucide-react";
import { Fragment, useState, type ReactNode } from "react";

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
  authLabel,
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
import { PolicyReferenceNote } from "@/components/policy-reference/policy-reference-note";
import { policyReferenceSentence } from "@/components/policy-reference/policy-reference-summary";

type Translate = ReturnType<typeof useT>["t"];
type LookupOperator = "EXISTS_IN" | "NOT_EXISTS_IN";

const K = "POLICY_REFERENCE";

/** The access rule row's chip: every column of a rule is one of these, filled, not set, or not reachable yet. */
const CHIP =
  "flex h-8 min-w-0 max-w-full items-center justify-center gap-1.5 rounded-md border px-3 text-center text-xs font-semibold transition-colors";
const CHIP_FILLED = "border-border/70 bg-muted/70 text-foreground hover:bg-muted";
const CHIP_EMPTY = "border-dashed border-border/50 bg-background text-muted-foreground hover:bg-muted/30";
const CHIP_OFF = "cursor-not-allowed border-dashed border-border/40 text-muted-foreground/40";
/** A schema or field that no longer exists, or doesn't fit: orange, as the rest of the console's warnings. */
const CHIP_WARN =
  "border-warning-600 bg-warning-50 text-warning-800 hover:bg-warning-100 dark:bg-warning-900/30 dark:text-warning-500";
/** The WHERE rows' first chip: always the schema looked into, so it can't be changed there. */
const CHIP_FIXED = "cursor-default border-border/70 bg-background text-muted-foreground";

function Warning({ children }: Readonly<{ children: string }>) {
  return (
    <p role="alert" className="flex items-start gap-1.5 text-[11.5px] leading-relaxed text-warning-800 dark:text-warning-500">
      <AlertTriangle className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
      <span>{children}</span>
    </p>
  );
}

function chipTone({ disabled, warn, filled }: Readonly<{ disabled?: boolean; warn?: boolean; filled: boolean }>) {
  if (disabled) return CHIP_OFF;
  if (warn) return CHIP_WARN;
  return filled ? CHIP_FILLED : CHIP_EMPTY;
}

/** A chip that opens a menu below it, as the access rule row's operand and operator chips do. */
function ChipMenu({
  text,
  placeholder,
  ariaLabel,
  warn,
  disabled,
  icon,
  contentClassName,
  onOpenChange,
  children,
}: Readonly<{
  text: string;
  placeholder: string;
  ariaLabel: string;
  warn?: boolean;
  disabled?: boolean;
  icon?: ReactNode;
  contentClassName?: string;
  onOpenChange?: (open: boolean) => void;
  children: (close: () => void) => ReactNode;
}>) {
  const [open, setOpen] = useState(false);
  const changeOpen = (next: boolean) => {
    setOpen(next);
    onOpenChange?.(next);
  };
  return (
    <Popover open={!disabled && open} onOpenChange={changeOpen}>
      <PopoverTrigger asChild>
        <button
          type="button"
          role="combobox"
          aria-expanded={!disabled && open}
          aria-label={disabled ? undefined : ariaLabel}
          aria-hidden={disabled || undefined}
          disabled={disabled}
          className={cn(CHIP, chipTone({ disabled, warn, filled: Boolean(text) }))}
        >
          {icon}
          <span className="block truncate">{text || placeholder}</span>
        </button>
      </PopoverTrigger>
      <PopoverContent className={cn("w-56 p-0", contentClassName)} align="start">
        {children(() => changeOpen(false))}
      </PopoverContent>
    </Popover>
  );
}

interface MenuOption {
  value: string;
  label: string;
  disabled?: boolean;
}

function OptionList({ options, selected, onPick }: Readonly<{ options: MenuOption[]; selected?: string; onPick: (value: string) => void }>) {
  return (
    <Command>
      <CommandList>
        <CommandGroup>
          {options.map((option) => (
            <CommandItem key={option.value} value={option.value} disabled={option.disabled} onSelect={() => onPick(option.value)}>
              <Check className={cn("mr-1.5 h-3.5 w-3.5 shrink-0", selected === option.value ? "opacity-100" : "opacity-0")} />
              {option.label}
            </CommandItem>
          ))}
        </CommandGroup>
      </CommandList>
    </Command>
  );
}

/** What the lookup points at and what of it still exists, from its value and the schemas the API offers. */
function referenceState(value: PolicyReference | undefined, schemas: readonly PolicyReferenceTargetSchema[] | undefined, isSystemPolicy: boolean, leftFieldType: string) {
  const loading = schemas === undefined;
  const { entities, systemEntities } = allowedTargets(schemas ?? [], isSystemPolicy);
  const schemaName = value?.schemaName ?? "";
  const fieldName = value?.fieldName ?? "";
  const target = schemaName ? [...entities, ...systemEntities].find((s) => s.schemaName === schemaName) : undefined;
  const targetMissing = !loading && !!schemaName && !target;
  /** A system schema's policy pointing at a tenant schema that does exist: refused on save (section 9). */
  const tenantTargetOnSystem = targetMissing && isSystemPolicy && (schemas ?? []).some((s) => s.schemaName === schemaName && !s.isSystemEntity);
  const fieldOptions = target ? targetFieldOptions(target, leftFieldType) : [];
  const chosen = fieldOptions.find((o) => o.name === fieldName);
  const fieldMissing = !!target && !!fieldName && !chosen;
  const fieldIncompatible = !!target && !!chosen && !chosen.enabled;
  const noneFits = !!target && !fieldOptions.some((o) => o.enabled);
  return {
    loading,
    entities,
    systemEntities,
    schemaName,
    fieldName,
    target,
    targetMissing,
    tenantTargetOnSystem,
    fieldOptions,
    fieldMissing,
    fieldIncompatible,
    noneFits,
  };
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
   * Called with the schema menu's search text as it is typed ("" when it closes). `schemas` may hold only the
   * first schemas of each group: the editor searches the server with it and adds what it finds to `schemas`.
   */
  onTargetSearch?: (keyword: string) => void;
  /** The schema the policy is on: named "this schema" in the menu and in the rule's sentence. */
  policySchemaName?: string;
  /** The record's field on the rule's left and the lookup operator, for the rule's sentence. */
  leftFieldName?: string;
  operator?: LookupOperator;
}

function SchemaItem({
  schema,
  selected,
  meta,
  onSelect,
}: Readonly<{ schema: PolicyReferenceTargetSchema; selected: boolean; meta: string; onSelect: () => void }>) {
  return (
    <CommandItem value={schema.schemaName} keywords={schema.description ? [schema.description] : undefined} onSelect={onSelect} className="items-start gap-2">
      <Database className={cn("mt-0.5 h-3.5 w-3.5 shrink-0", selected ? "text-primary" : "text-muted-foreground")} aria-hidden />
      <span className="flex min-w-0 flex-1 flex-col">
        <span className="truncate">{schema.schemaName}</span>
        {schema.description && <span className="truncate text-[11px] text-muted-foreground">{schema.description}</span>}
      </span>
      <span className="shrink-0 text-[11px] text-muted-foreground">{meta}</span>
      <Check className={cn("mt-0.5 h-3.5 w-3.5 shrink-0", selected ? "opacity-100" : "opacity-0")} aria-hidden />
    </CommandItem>
  );
}

/**
 * The two chips that follow "exists in" / "doesn't exist in" in an access rule's row, where Auth and UserId follow
 * a normal operator: the schema looked into, then its field the rule's value must be among (design section 10).
 */
export function PolicyReferenceTargetChips({
  value,
  leftFieldType,
  schemas,
  isSystemPolicy,
  onChange,
  i18nModule = DEFAULT_POLICY_REFERENCE_I18N,
  onTargetSearch,
  policySchemaName,
}: Readonly<PolicyReferenceConditionProps>) {
  const { t } = useT(i18nModule);
  const [search, setSearch] = useState("");
  const state = referenceState(value, schemas, isSystemPolicy, leftFieldType);
  const { schemaName, fieldName, target, targetMissing } = state;

  const changeSearch = (text: string) => {
    setSearch(text);
    onTargetSearch?.(text);
  };
  const schemaMeta = (schema: PolicyReferenceTargetSchema) => {
    if (policySchemaName && schema.schemaName === policySchemaName) return t(`${K}.THIS_SCHEMA`);
    if (schema.isSystemEntity) return t(`${K}.SYSTEM`);
    return t(`${K}.FIELDS_COUNT`, { count: schema.fields.length });
  };
  const groups = [
    { heading: t(`${K}.YOUR_SCHEMAS`), schemas: state.entities },
    { heading: t(`${K}.PLATFORM`), schemas: state.systemEntities },
  ].filter((group) => group.schemas.length > 0);

  const schemaText = targetMissing ? t(`${K}.SCHEMA_MISSING_CHIP`, { schema: schemaName }) : schemaName;
  const fieldWarn = targetMissing || state.fieldMissing || state.fieldIncompatible;

  return (
    <>
      <ChipMenu
        text={schemaText}
        placeholder={t(`${K}.CHOOSE_SCHEMA`)}
        ariaLabel={schemaName ? t(`${K}.TARGET_SCHEMA_IS`, { schema: schemaText }) : t(`${K}.TARGET_SCHEMA`)}
        warn={targetMissing}
        icon={schemaName && !targetMissing ? <Database className="h-3.5 w-3.5 shrink-0 text-primary" aria-hidden /> : undefined}
        contentClassName="w-72"
        onOpenChange={(open) => {
          if (!open && search) changeSearch("");
        }}
      >
        {(close) => (
          <Command>
            <CommandInput placeholder={t(`${K}.SEARCH_SCHEMAS`)} value={search} onValueChange={changeSearch} />
            {isSystemPolicy && <p className="px-3 pt-2 text-[11px] leading-snug text-muted-foreground">{t(`${K}.SYSTEM_ONLY`)}</p>}
            <CommandList className="max-h-[280px]">
              <CommandEmpty>{state.loading ? t(`${K}.LOADING`) : t(`${K}.NO_SCHEMA_FOUND`)}</CommandEmpty>
              {groups.map((group) => (
                <CommandGroup key={group.heading} heading={group.heading}>
                  {group.schemas.map((schema) => (
                    <SchemaItem
                      key={`${schema.isSystemEntity}-${schema.schemaName}`}
                      schema={schema}
                      selected={schema.schemaName === schemaName}
                      meta={schemaMeta(schema)}
                      onSelect={() => {
                        close();
                        if (schema.schemaName !== schemaName || targetMissing) {
                          onChange({ schemaName: schema.schemaName, fieldName: compatibleTargetFields(schema, leftFieldType)[0] ?? "" });
                        }
                      }}
                    />
                  ))}
                </CommandGroup>
              ))}
            </CommandList>
          </Command>
        )}
      </ChipMenu>

      {targetMissing && fieldName ? (
        // The schema is gone, so its fields can't be listed: the stored field stays, in the warning colour.
        <span className={cn(CHIP, CHIP_WARN, "cursor-default")}>{fieldName}</span>
      ) : (
        <ChipMenu
          text={fieldName}
          placeholder={t(`${K}.FIELD_PLACEHOLDER`)}
          ariaLabel={fieldName ? t(`${K}.TARGET_FIELD_IS`, { field: fieldName }) : t(`${K}.TARGET_FIELD`)}
          warn={fieldWarn}
          disabled={!target}
        >
          {(close) => (
            <OptionList
              options={state.fieldOptions.map((option) => ({ value: option.name, label: option.name, disabled: !option.enabled }))}
              selected={fieldName}
              onPick={(next) => {
                close();
                onChange({ ...value, schemaName, fieldName: next });
              }}
            />
          )}
        </ChipMenu>
      )}
    </>
  );
}

/** All match / Any matches for one group of the WHERE box: the rule set's own Match all / Match any control. */
function CombineSwitch({ operator, t, onChange }: Readonly<{ operator: number; t: Translate; onChange: (operator: number) => void }>) {
  const options = [
    { value: REFERENCE_LOGIC.AND, label: t(`${K}.ALL_MATCH`) },
    { value: REFERENCE_LOGIC.OR, label: t(`${K}.ANY_MATCHES`) },
  ];
  return (
    <fieldset aria-label={t(`${K}.HOW_CONDITIONS_COMBINE`)} className="m-0 flex w-fit min-w-0 items-center gap-0.5 rounded-md border border-border/50 bg-background p-0.5">
      {options.map((option) => {
        const selected = operator === option.value;
        return (
          <button
            key={option.value}
            type="button"
            aria-pressed={selected}
            onClick={() => onChange(option.value)}
            className={cn(
              "rounded-sm px-2.5 py-1 text-[11px] font-semibold transition-colors",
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

/** A typed fixed value: a chip like the access row's value chip, a text box while it is being typed. */
function StaticValueChip({
  text,
  isList,
  isNumber,
  t,
  onChange,
}: Readonly<{ text: string; isList: boolean; isNumber: boolean; t: Translate; onChange: (text: string) => void }>) {
  const [editing, setEditing] = useState(false);
  if (editing) {
    return (
      <Input
        autoFocus
        aria-label={t(`${K}.VALUE`)}
        inputMode={isNumber ? "decimal" : undefined}
        placeholder={isList ? t(`${K}.LIST_PLACEHOLDER`) : t(`${K}.VALUE_PLACEHOLDER`)}
        value={text}
        onChange={(e) => onChange(e.target.value)}
        onBlur={() => setEditing(false)}
        onKeyDown={(e) => {
          // Enter ends the typing; it never submits the rule set's form.
          if (e.key === "Enter") {
            e.preventDefault();
            setEditing(false);
          }
        }}
        className="h-8 w-44 min-w-0 rounded-md px-3 font-mono text-xs"
      />
    );
  }
  return (
    <button
      type="button"
      aria-label={text ? t(`${K}.VALUE_IS`, { value: text }) : t(`${K}.SET_VALUE`)}
      onClick={() => setEditing(true)}
      className={cn(CHIP, chipTone({ filled: Boolean(text) }))}
    >
      <span className="block truncate">{text || t(`${K}.NOT_SET`)}</span>
    </button>
  );
}

const SOURCE_AUTH = "auth";
const SOURCE_STATIC = "static";

/** One WHERE condition as a row of chips: the target (fixed), its field, the operator, Auth or Static Value, the value. */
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

  let sourceText = t(`${K}.SOURCE_STATIC`);
  if (isRecordField) sourceText = t(`${K}.SOURCE_RECORD`);
  else if (isAuth) sourceText = t(`${K}.SOURCE_AUTH`);
  const sourceOptions: MenuOption[] = [
    ...(auths.length > 0 ? [{ value: SOURCE_AUTH, label: t(`${K}.SOURCE_AUTH`) }] : []),
    { value: SOURCE_STATIC, label: t(`${K}.SOURCE_STATIC`) },
  ];
  const pickSource = (next: string) =>
    onChange(
      next === SOURCE_AUTH
        ? { ...rule, rightSource: REFERENCE_SOURCE.AUTH, rightOperand: auths[0].value, rightOperands: [], staticValue: null }
        : { ...rule, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", rightOperands: [], staticValue: whereStaticValue(rule.operator, "") },
    );
  let selectedSource = SOURCE_STATIC;
  if (isRecordField) selectedSource = "";
  else if (isAuth) selectedSource = SOURCE_AUTH;

  return (
    <div className="flex flex-col gap-1.5">
      <div className="flex items-start gap-1.5">
        <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
          <span className={cn(CHIP, CHIP_FIXED)}>{schemaName}</span>
          <ChipMenu
            text={rule.leftOperand}
            placeholder={t(`${K}.NOT_SET`)}
            ariaLabel={t(`${K}.WHERE_FIELD_IS`, { field: rule.leftOperand })}
            warn={missing}
          >
            {(close) => (
              <OptionList
                options={fields.map((f) => ({ value: f.name, label: f.name }))}
                selected={rule.leftOperand}
                onPick={(name) => {
                  close();
                  onChange(fitRule({ ...rule, leftOperand: name }, fields.find((f) => f.name === name)));
                }}
              />
            )}
          </ChipMenu>
          <ChipMenu
            text={operatorLabel(rule.operator)}
            placeholder={t(`${K}.NOT_SET`)}
            ariaLabel={t(`${K}.WHERE_OPERATOR_IS`, { operator: operatorLabel(rule.operator) })}
          >
            {(close) => (
              <OptionList
                options={operators.map((operator) => ({ value: String(operator), label: operatorLabel(operator) }))}
                selected={String(rule.operator)}
                onPick={(next) => {
                  close();
                  onChange(fitRule({ ...rule, operator: Number(next) }, field));
                }}
              />
            )}
          </ChipMenu>
          {needsValue && (
            <ChipMenu text={sourceText} placeholder={t(`${K}.NOT_SET`)} ariaLabel={t(`${K}.COMPARE_WITH_IS`, { source: sourceText })} warn={isRecordField}>
              {(close) => (
                <OptionList
                  options={sourceOptions}
                  selected={selectedSource}
                  onPick={(next) => {
                    close();
                    if (next !== selectedSource) pickSource(next);
                  }}
                />
              )}
            </ChipMenu>
          )}
          {needsValue && isAuth && auths.length > 0 && (
            <ChipMenu
              text={authLabel(rule.rightOperand)}
              placeholder={t(`${K}.NOT_SET`)}
              ariaLabel={t(`${K}.CURRENT_USER_VALUE_IS`, { value: authLabel(rule.rightOperand) })}
            >
              {(close) => (
                <OptionList
                  options={auths.map((auth) => ({ value: auth.value, label: auth.label }))}
                  selected={auths.find((auth) => auth.value.toLowerCase() === rule.rightOperand.toLowerCase())?.value}
                  onPick={(next) => {
                    close();
                    onChange({ ...rule, rightOperand: next });
                  }}
                />
              )}
            </ChipMenu>
          )}
          {needsValue && !isRecordField && (!isAuth || auths.length === 0) && (
            <StaticValueChip
              text={isAuth ? "" : staticText}
              isList={isList}
              isNumber={kind === "number"}
              t={t}
              onChange={(text) =>
                onChange({ ...rule, rightSource: REFERENCE_SOURCE.STATIC_VALUE, rightOperand: "", rightOperands: [], staticValue: whereStaticValue(rule.operator, text) })
              }
            />
          )}
        </div>
        <Button
          type="button"
          variant="ghost"
          size="icon"
          className="mt-0.5 h-7 w-7 shrink-0 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
          aria-label={t(`${K}.REMOVE_CONDITION`)}
          onClick={onRemove}
        >
          <X className="h-3.5 w-3.5" strokeWidth={2.25} />
        </Button>
      </div>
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
  const combine = items.length > 0 && <CombineSwitch operator={group.logicalOperator} t={t} onChange={(logicalOperator) => onChange({ ...group, logicalOperator })} />;

  return (
    <div className="flex flex-col gap-2">
      {depth === 1 ? (
        <div className="flex items-center gap-2">
          <span className="text-xs font-semibold text-muted-foreground">{t(`${K}.WHERE`)}</span>
          {combine}
        </div>
      ) : (
        combine
      )}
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
            <div role="group" aria-label={t(`${K}.WHERE_GROUP`)} className="rounded-lg border border-border/60 bg-background p-2.5">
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
      <div className="flex flex-wrap gap-1">
        <Button
          type="button"
          variant="ghost"
          size="sm"
          className="h-7 w-fit gap-1 px-2 text-xs font-semibold text-primary hover:text-primary"
          onClick={() => onChange({ ...group, rules: [...rules, newWhereRule(firstField)] })}
        >
          <Plus className="h-3.5 w-3.5" />
          {t(`${K}.ADD_CONDITION`)}
        </Button>
        {depth < POLICY_REFERENCE_MAX_DEPTH && (
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-7 w-fit gap-1 px-2 text-xs font-semibold text-primary hover:text-primary"
            onClick={() => onChange({ ...group, nestedGroups: [...nested, newWhereGroup(firstField)] })}
          >
            <SquarePlus className="h-3.5 w-3.5" />
            {t(`${K}.ADD_GROUP`)}
          </Button>
        )}
      </div>
    </div>
  );
}

/**
 * What goes under a lookup rule's row: why its target or field can't be used (PD6), the WHERE box narrowing which
 * of the target's rows count, the rule in one sentence, and the limits line whose "How it works" opens the full note.
 */
export function PolicyReferenceDetails({
  value,
  leftFieldType,
  schemas,
  isSystemPolicy,
  onChange,
  i18nModule = DEFAULT_POLICY_REFERENCE_I18N,
  policySchemaName,
  leftFieldName,
  operator,
}: Readonly<PolicyReferenceConditionProps>) {
  const { t } = useT(i18nModule);
  const state = referenceState(value, schemas, isSystemPolicy, leftFieldType);
  const { schemaName, fieldName, target, targetMissing } = state;
  const fields = target ? whereFields(target) : [];
  const filter = value?.filter ?? { logicalOperator: REFERENCE_LOGIC.AND, rules: [], nestedGroups: [] };
  const setFilter = (next: PolicyReferenceGroup) =>
    onChange(hasWhereConditions(next) || (next.nestedGroups ?? []).length > 0 ? { schemaName, fieldName, filter: next } : { schemaName, fieldName });

  let targetWarning = "";
  if (targetMissing) {
    targetWarning = state.tenantTargetOnSystem ? t(`${K}.SYSTEM_POLICY_TENANT_TARGET`) : t(`${K}.TARGET_GONE`, { schema: schemaName });
  }
  const sentence =
    value && target && fieldName && policySchemaName && leftFieldName && operator
      ? policyReferenceSentence(policySchemaName, leftFieldName, operator, value, i18nModule)
      : "";

  if (!schemaName) return null;
  return (
    <div className="flex flex-col gap-2">
      {targetWarning && <Warning>{targetWarning}</Warning>}
      {state.fieldMissing && <Warning>{t(`${K}.FIELD_MISSING`, { field: fieldName, schema: schemaName })}</Warning>}
      {state.fieldIncompatible && <Warning>{t(`${K}.FIELD_INCOMPATIBLE`, { field: fieldName, schema: schemaName })}</Warning>}
      {state.noneFits && !state.fieldMissing && !state.fieldIncompatible && <Warning>{t(`${K}.NO_MATCHING_FIELD`, { schema: schemaName })}</Warning>}

      {target && (
        <div role="group" aria-label={t(`${K}.WHERE_BOX`)} className="ml-4 rounded-md border border-border/60 bg-muted/30 p-2.5">
          <WhereGroup group={filter} depth={1} fields={fields} schemaName={schemaName} t={t} onChange={setFilter} />
        </div>
      )}

      {sentence && <p className="text-[12.5px] leading-relaxed text-foreground/80">{sentence}</p>}
      {target && value && <PolicyReferenceNote reference={value} i18nModule={i18nModule} />}
    </div>
  );
}

/**
 * The lookup on its own: its chips in a row, then what goes under it. The access rule rows place the two parts
 * themselves, the chips inside their own row; this is the same for a caller with no row.
 */
export function PolicyReferenceCondition(props: Readonly<PolicyReferenceConditionProps>) {
  return (
    <div className="flex flex-col gap-2.5">
      <div className="flex flex-wrap items-center gap-1.5">
        <PolicyReferenceTargetChips {...props} />
      </div>
      <PolicyReferenceDetails {...props} />
    </div>
  );
}
