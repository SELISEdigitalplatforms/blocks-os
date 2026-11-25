"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import {
  Command,
  CommandGroup,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { FormField } from "@/components/ui-kits/form/form";
import { Input } from "@/components/ui-kits/input/input";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { PolicyReferenceCondition } from "@/components/policy-reference/policy-reference-condition";
import {
  PolicyReferenceOperatorGroup,
  type PolicyReferenceOperatorOption,
} from "@/components/policy-reference/policy-reference-operator-group";
import {
  typeFamily,
  type PolicyReference,
  type PolicyReferenceTargetSchema,
} from "@/components/policy-reference/policy-reference.model";
import { PrincipalSelector } from "@/modules/data/data-gateway/components/schema-access-control/principal-selector";
import {
  AUTH_FIELD_OPTIONS,
  AUTH_STRING_FIELDS,
  COMPARE_SOURCE_OPTIONS,
  CROSS_SCHEMA_OPERATORS,
  CROSS_SCHEMA_OPERATOR_KEYS,
  FIELD_TYPE_CATEGORY,
  IN_OPERATORS,
  MAX_NESTED_FIELD_DEPTH,
  NULL_OPERATORS,
  OPERATORS_BY_CATEGORY,
  RULE_OPERATORS,
  RULE_SOURCE_OPTIONS,
  RULE_SOURCE_TYPES,
  getFieldTypeCategory,
  type FieldTypeCategory,
} from "@/modules/data/data-gateway/constants/schema-access-control";
import {
  BOOLEAN_VALUES,
  TEXT_VALUE_SPEC,
  displayStaticValue,
  fromDateInput,
  splitList,
  staticValueSpec,
  toDateInput,
  type StaticValueSpec,
} from "@/modules/data/data-gateway/utils/rule-static-value";
import { useReferenceTargets } from "@/modules/data/data-gateway/hooks/use-configuration";
import { useDebounce } from "@/modules/data/hooks/use-debounce";
import type { IPolicyReference } from "@/modules/data/data-gateway/models/data-service";
import type { RuleSetFormValues } from "@/modules/data/data-gateway/utils/schema-access-control.utils";
import { cn } from "@/lib/utils";
import { CheckIcon } from "@radix-ui/react-icons";
import { AlertTriangle, ChevronDown, X } from "lucide-react";
import { useEffect, useRef, useState, type MutableRefObject } from "react";
import { useFormContext } from "react-hook-form";
import { useT } from "@seliseblocks/genesis-os/i18n";

const RULE_CONDITION_ROW_NOT_SET = "RULE_CONDITION_ROW.NOT_SET";

export type RuleCellKey = "source" | "field" | "operator" | "compareSource" | "compareValue";

export interface SchemaField {
  name: string;
  type?: string | null;
  isArray?: boolean | null;
  /** Allowed values when type is Enum. */
  enumValues?: string[] | null;
  /** Nested properties for child-schema (object) fields, e.g. AddressInfo's own fields */
  fields?: SchemaField[];
}

interface SchemaFieldOption {
  label: string;
  value: string;
  type?: string | null;
  isArray?: boolean | null;
  enumValues?: string[] | null;
}

/** Each schema once (an Entity and a system entity may share a name), in first-seen order. */
const uniqueSchemas = (schemas: readonly PolicyReferenceTargetSchema[]): PolicyReferenceTargetSchema[] => {
  const seen = new Set<string>();
  return schemas.filter((schema) => {
    const key = `${schema.isSystemEntity}-${schema.schemaName}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
};

/**
 * Flattens a (possibly nested) schema field tree into dotted-path leaf options,
 * e.g. AddressInfo.StreetNo, capped at MAX_NESTED_FIELD_DEPTH to mirror the
 * server's GraphQlConstant.MaxNestedLevelIterationLimit.
 */
const flattenSchemaFields = (
  items: SchemaField[],
  parentPath = "",
  depth = 1,
): SchemaFieldOption[] =>
  items.flatMap((f) => {
    const value = parentPath ? `${parentPath}.${f.name}` : f.name;
    if (f.fields?.length) {
      if (depth >= MAX_NESTED_FIELD_DEPTH) return [];
      return flattenSchemaFields(f.fields, value, depth + 1);
    }
    return [{ label: value, value, type: f.type, isArray: f.isArray, enumValues: f.enumValues }];
  });

/**
 * The option lists and type rules a condition row picks from. They depend on
 * the schema being edited, so the form builds them once and hands the same set
 * to every row, in every group.
 */
export const createRuleBuilderHelpers = (schemaFields: SchemaField[], schemaName: string) => {
  /** Schema fields flattened to dotted-path leaf options (e.g. AddressInfo.StreetNo) */
  const schemaFieldOptions = flattenSchemaFields(schemaFields);

  const getFieldOptions = (source: string) => {
    if (source === RULE_SOURCE_TYPES.AUTH) return AUTH_FIELD_OPTIONS;
    if (source === RULE_SOURCE_TYPES.SCHEMA_FIELD) return schemaFieldOptions;
    return [];
  };

  /** Resolve field type category from left source + field name */
  const getLeftFieldCategory = (
    source: string,
    fieldName: string,
  ): FieldTypeCategory | undefined => {
    if (!source || !fieldName) return undefined;
    if (source === RULE_SOURCE_TYPES.AUTH) {
      return AUTH_FIELD_OPTIONS.find((o) => o.value === fieldName)?.category;
    }
    if (source === RULE_SOURCE_TYPES.SCHEMA_FIELD) {
      const sf = schemaFieldOptions.find((f) => f.value === fieldName);
      return getFieldTypeCategory(sf?.type, sf?.isArray);
    }
    return undefined;
  };

  /**
   * How the static value compared with this left operand is entered. Only a property of the
   * schema has a type to follow; Auth values and a static left operand stay text.
   */
  const getStaticValueSpec = (source: string, fieldName: string): StaticValueSpec => {
    if (source !== RULE_SOURCE_TYPES.SCHEMA_FIELD || !fieldName) return TEXT_VALUE_SPEC;
    const sf = schemaFieldOptions.find((f) => f.value === fieldName);
    return sf ? staticValueSpec(sf.type, sf.isArray, sf.enumValues) : TEXT_VALUE_SPEC;
  };

  /** Filter RULE_OPERATORS to those valid for the category (all if unknown) */
  const getFilteredOperators = (
    category: FieldTypeCategory | undefined,
    source?: string,
    fieldName?: string,
  ) => {
    if (!category) return RULE_OPERATORS;
    const allowed = [...OPERATORS_BY_CATEGORY[category]];
    // Auth → roles: also allow IN / NOT_IN
    if (source === RULE_SOURCE_TYPES.AUTH && fieldName === "roles" && !allowed.includes("IN")) {
      allowed.push("IN", "NOT_IN");
    }
    return RULE_OPERATORS.filter((op) => allowed.includes(op.value));
  };

  /** Left-side source options with the schema field option labeled by the current schema's name */
  const ruleSourceOptions = RULE_SOURCE_OPTIONS.map((opt) =>
    opt.value === RULE_SOURCE_TYPES.SCHEMA_FIELD && schemaName
      ? { ...opt, label: schemaName }
      : opt,
  );

  /** Compare source options with the schema field option labeled by the current schema's name */
  const compareSourceOptions = COMPARE_SOURCE_OPTIONS.map((opt) =>
    opt.value === RULE_SOURCE_TYPES.SCHEMA_FIELD && schemaName
      ? { ...opt, label: schemaName }
      : opt,
  );

  /** Filter compare source options by category */
  const getFilteredCompareSourceOptions = (category: FieldTypeCategory | undefined) => {
    if (!category) return compareSourceOptions;
    // No Auth value is a number, a date or a bool, so Auth is no match for those.
    if (
      category === FIELD_TYPE_CATEGORY.NUMERIC ||
      category === FIELD_TYPE_CATEGORY.DATE ||
      category === FIELD_TYPE_CATEGORY.BOOLEAN
    ) {
      return compareSourceOptions.filter((o) => o.value !== RULE_SOURCE_TYPES.AUTH);
    }
    return compareSourceOptions;
  };

  /** Filter right-side field options based on left operand category */
  const getRightFieldOptions = (cmpSource: string, category: FieldTypeCategory | undefined) => {
    if (cmpSource === RULE_SOURCE_TYPES.AUTH) {
      if (!category) return AUTH_FIELD_OPTIONS;
      // Array left → only string auth fields (userId, email)
      if (category === FIELD_TYPE_CATEGORY.ARRAY) return AUTH_STRING_FIELDS;
      return AUTH_FIELD_OPTIONS;
    }
    if (cmpSource === RULE_SOURCE_TYPES.SCHEMA_FIELD) {
      if (!category) return schemaFieldOptions;
      // An Enum value is stored as text, so it compares with text and the other way round.
      const isTextLike = (cat: FieldTypeCategory) =>
        cat === FIELD_TYPE_CATEGORY.STRING || cat === FIELD_TYPE_CATEGORY.ENUM;
      return schemaFieldOptions.filter((f) => {
        const fCat = getFieldTypeCategory(f.type, f.isArray);
        if (category === FIELD_TYPE_CATEGORY.STRING || category === FIELD_TYPE_CATEGORY.ENUM) {
          return isTextLike(fCat) || fCat === FIELD_TYPE_CATEGORY.ARRAY;
        }
        if (category === FIELD_TYPE_CATEGORY.ARRAY) {
          // Collection operators can compare against either one string or
          // another string-array schema field.
          return isTextLike(getFieldTypeCategory(f.type, false));
        }
        if (
          category === FIELD_TYPE_CATEGORY.NUMERIC ||
          category === FIELD_TYPE_CATEGORY.DATE ||
          category === FIELD_TYPE_CATEGORY.BOOLEAN
        ) {
          return getFieldTypeCategory(f.type, false) === category;
        }
        return true;
      });
    }
    return [];
  };

  return {
    getFieldOptions,
    getLeftFieldCategory,
    getStaticValueSpec,
    getFilteredOperators,
    getFilteredCompareSourceOptions,
    getRightFieldOptions,
    ruleSourceOptions,
  };
};

export type RuleBuilderHelpers = ReturnType<typeof createRuleBuilderHelpers>;

/**
 * What the rule set allows of the "Another schema" operators (EXISTS_IN / NOT_EXISTS_IN), the same for every row:
 * why they can't be picked here, if so; the schemas a lookup may look into (undefined while loading); and whether
 * the policy is on a system schema, which may only look into system entities.
 */
export interface CrossSchemaRowContext {
  block: "deny" | "level" | undefined;
  schemas: readonly PolicyReferenceTargetSchema[] | undefined;
  isSystemPolicy: boolean;
}

/**
 * Which condition row + column is currently showing its editor instead of its
 * filled/"Not set" chip, and the shared row-element registry. Owned once by the
 * form so only one cell is ever open across every group.
 */
export interface RuleBuilderContext extends RuleBuilderHelpers {
  projectKey: string;
  crossSchema: CrossSchemaRowContext;
  openCell: { ruleId: string; key: RuleCellKey } | null;
  setOpenCellSynced: (value: { ruleId: string; key: RuleCellKey } | null) => void;
  openCellRef: MutableRefObject<{ ruleId: string; key: RuleCellKey } | null>;
  rowRefs: MutableRefObject<Map<string, HTMLDivElement>>;
}

/**
 * Scrolls a newly appended row into view and focuses it. It's added at the end
 * of its list — easy to miss if the form is already scrolled or has several
 * rules — and the form's own content scrolls independently of the page, so
 * nothing else would carry the view down to it.
 */
export const useFocusNewRow = (
  fields: { id: string }[],
  rowRefs: MutableRefObject<Map<string, HTMLDivElement>>,
) => {
  const previousCountRef = useRef(fields.length);
  useEffect(() => {
    if (fields.length > previousCountRef.current) {
      const newRow = fields[fields.length - 1];
      const rowEl = newRow && rowRefs.current.get(newRow.id);
      rowEl?.scrollIntoView({ behavior: "smooth", block: "nearest" });
      rowEl?.querySelector<HTMLElement>("button")?.focus();
    }
    previousCountRef.current = fields.length;
  }, [fields, rowRefs]);
};

interface RuleConditionRowProps {
  /** Form path of this row, e.g. `rules.0` or `nestedGroups.1.rules.0`. */
  basePath: string;
  /** Stable field id from the owning `useFieldArray`. */
  ruleId: string;
  /** Screen-reader name, e.g. "Condition 1". */
  conditionLabel: string;
  /** What this row does to the one before it: "When" for the first, then "And" / "Or". */
  lead: string;
  ctx: RuleBuilderContext;
  onRemove: () => void;
}

export const RuleConditionRow = ({
  basePath,
  ruleId,
  conditionLabel,
  lead,
  ctx,
  onRemove,
}: RuleConditionRowProps) => {
  const { t } = useT("data.gateway.access");
  const form = useFormContext<RuleSetFormValues>();
  const {
    getFieldOptions,
    getLeftFieldCategory,
    getStaticValueSpec,
    getFilteredOperators,
    getFilteredCompareSourceOptions,
    getRightFieldOptions,
    ruleSourceOptions,
    projectKey,
    crossSchema,
    openCell,
    setOpenCellSynced,
    openCellRef,
    rowRefs,
  } = ctx;

  /** Typed against row 0 of the root list; the real prefix is only known at runtime. */
  const path = (key: RuleCellKey) => `${basePath}.${key}` as `rules.0.${RuleCellKey}`;
  const referencePath = `${basePath}.reference` as "rules.0.reference";

  const source = form.watch(path("source"));
  const leftField = form.watch(path("field"));
  const operatorValue = form.watch(path("operator"));
  const compareSource = form.watch(path("compareSource"));
  const compareValue = form.watch(path("compareValue"));
  const fieldOptions = getFieldOptions(source);
  const category = getLeftFieldCategory(source, leftField);
  const filteredOperators = getFilteredOperators(category, source, leftField);
  const filteredCompareSourceOptions = getFilteredCompareSourceOptions(category);
  const compareFieldOptions = getRightFieldOptions(compareSource, category);
  const isStaticValue = source === RULE_SOURCE_TYPES.STATIC_VALUE;
  const isNullOperator = NULL_OPERATORS.includes(operatorValue);
  const isCompareStatic = compareSource === RULE_SOURCE_TYPES.STATIC_VALUE;
  const isInOp = IN_OPERATORS.includes(operatorValue);
  const isDirectValueOp = ["REGEX", "START_WITH", "END_WITH"].includes(operatorValue);
  /** "Exists in another schema" and its negation: a lookup in place of the right side. */
  const isLookupOp = CROSS_SCHEMA_OPERATOR_KEYS.includes(operatorValue);
  const reference = form.watch(referencePath) as PolicyReference | undefined;
  /** A lookup matches the record's own property, by type: text with text, numbers with numbers. */
  const leftOption =
    source === RULE_SOURCE_TYPES.SCHEMA_FIELD
      ? fieldOptions.find((option) => option.value === leftField)
      : undefined;
  const leftFieldType = (leftOption && "type" in leftOption ? leftOption.type : "") ?? "";
  const offersLookups = typeFamily(leftFieldType).length > 0;
  /** A lookup the platform doesn't allow yet (stored before the level was lowered): read-only, removable. */
  const isLookupLocked = isLookupOp && crossSchema.block === "level";
  /** Once a target is picked, what the lookup still lacks (the field to match). */
  const referenceError = reference?.schemaName
    ? form.getFieldState(referencePath, form.formState).error?.message
    : undefined;
  const lookupBlockReason =
    crossSchema.block === "deny"
      ? t("RULE_CONDITION_ROW.ONLY_IN_ALLOW_RULE_SETS")
      : crossSchema.block === "level"
        ? t("RULE_CONDITION_ROW.AFTER_PLATFORM_UPDATE")
        : undefined;
  const lookupOperators: PolicyReferenceOperatorOption[] = offersLookups
    ? CROSS_SCHEMA_OPERATORS.map((option) => ({
        value: option.value,
        label: option.label,
        hint: option.hint,
        reason: lookupBlockReason,
      }))
    : [];
  // The picker's list holds the first schemas only; a stored target beyond them is fetched by name.
  const lookupTarget = isLookupOp ? (reference?.schemaName ?? "") : "";
  const targetListed =
    !crossSchema.schemas || !lookupTarget || crossSchema.schemas.some((s) => s.schemaName === lookupTarget);
  const { data: unlistedTarget } = useReferenceTargets("", !targetListed, lookupTarget);
  // The list holds at most 50 schemas per group: what the admin types is searched on the server, as the validation
  // rules' target picker does, and the matches are added to the list.
  const [targetSearch, setTargetSearch] = useState("");
  const targetKeyword = useDebounce(targetSearch.trim(), 300);
  const { data: searchedTargets } = useReferenceTargets(targetKeyword, isLookupOp && targetKeyword.length > 0);
  const lookupSchemas = crossSchema.schemas
    ? uniqueSchemas([
        ...crossSchema.schemas,
        ...(unlistedTarget?.data?.entities ?? []),
        ...(unlistedTarget?.data?.systemEntities ?? []),
        ...(targetKeyword ? (searchedTargets?.data?.entities ?? []) : []),
        ...(targetKeyword ? (searchedTargets?.data?.systemEntities ?? []) : []),
      ])
    : crossSchema.schemas;
  /** How a static right operand is entered: by the left property's type. */
  const valueSpec = getStaticValueSpec(source, leftField);
  const staticOptions =
    valueSpec.kind === "boolean"
      ? BOOLEAN_VALUES
      : valueSpec.kind === "enum"
        ? valueSpec.enumValues
        : [];
  /** Boolean and Enum take their static value from a dropdown: a list for In / Not in, else one. */
  const isStaticDropdown = isCompareStatic && !isDirectValueOp && staticOptions.length > 0;
  /**
   * Tenant-scoped principal selector eligibility.
   *
   * Requires the operator to be in a POSITIVE eligible set rather than merely
   * "not excluded", so nothing queries IAM before an operator is chosen.
   *
   * `roles` is an ARRAY field, so its operator surface is
   * CONTAIN/NOT_CONTAIN (+ IN/NOT_IN, which getFilteredOperators adds) - it
   * has no EQUAL. The spec's H1/example name EQUAL for roles, which this UI
   * cannot produce; CONTAIN/NOT_CONTAIN are its scalar operators.
   * `userId` is a STRING field, so EQUAL/NOT_EQUAL and also IN/NOT_IN are
   * reachable - hence userId can legitimately be multi-select.
   */
  const principalScalarOps =
    leftField === "roles" ? ["CONTAIN", "NOT_CONTAIN"] : ["EQUAL", "NOT_EQUAL"];
  const showPrincipalSelector =
    source === RULE_SOURCE_TYPES.AUTH &&
    (leftField === "roles" || leftField === "userId" || leftField === "email") &&
    isCompareStatic &&
    (principalScalarOps.includes(operatorValue) || IN_OPERATORS.includes(operatorValue));

  const selectedInValues = isInOp && compareValue ? splitList(compareValue) : [];

  const sourceLabel = ruleSourceOptions.find((option) => option.value === source)?.label;
  const leftFieldLabel =
    fieldOptions.find((option) => option.value === leftField)?.label ?? leftField;
  const operatorLabel = [...RULE_OPERATORS, ...CROSS_SCHEMA_OPERATORS].find(
    (option) => option.value === operatorValue,
  )?.label;
  const compareSourceLabel = filteredCompareSourceOptions.find(
    (option) => option.value === compareSource,
  )?.label;
  const compareValueLabel = isCompareStatic
    ? displayStaticValue(valueSpec, compareValue)
    : (compareFieldOptions.find((option) => option.value === compareValue)?.label ?? compareValue);
  /** A static value that does not fit its property (from the form's check). Empty values are not flagged here. */
  const compareValueError = compareValue
    ? form.getFieldState(path("compareValue"), form.formState).error?.message
    : undefined;

  const isCellActive = (key: RuleCellKey) => openCell?.ruleId === ruleId && openCell.key === key;

  const openCellFor = (key: RuleCellKey | null) =>
    setOpenCellSynced(key ? { ruleId: ruleId, key } : null);

  /**
   * One entry per table column, always rendered so a rule row stays
   * aligned under the header regardless of how much of it is filled in.
   * `applicable` hides a column the current operator has no use for
   * (e.g. right side for a null-check); `reachable` gates whether an
   * empty column can be opened yet (its prerequisite column is set).
   */
  const cellDefs: {
    key: RuleCellKey;
    title: string;
    label: string | undefined;
    applicable: boolean;
    reachable: boolean;
  }[] = [
    {
      key: "source",
      title: t("RULE_CONDITION_ROW.LEFT_OPERAND"),
      label: sourceLabel,
      applicable: true,
      reachable: true,
    },
    {
      key: "field",
      title: t("RULE_CONDITION_ROW.LEFT_VALUE"),
      label: leftFieldLabel,
      applicable: true,
      reachable: Boolean(source),
    },
    {
      key: "operator",
      title: t("RULE_CONDITION_ROW.OPERATOR"),
      label: operatorLabel,
      applicable: true,
      reachable: Boolean(leftField),
    },
    {
      key: "compareSource",
      title: t("RULE_CONDITION_ROW.RIGHT_OPERAND"),
      label: compareSourceLabel,
      applicable: !isNullOperator && !isDirectValueOp && !isLookupOp,
      reachable: Boolean(operatorValue),
    },
    {
      key: "compareValue",
      title: t("RULE_CONDITION_ROW.RIGHT_VALUE"),
      label: compareValueLabel,
      applicable: !isNullOperator && !isLookupOp,
      reachable: isDirectValueOp ? Boolean(operatorValue) : Boolean(compareSource),
    },
  ];

  /** A lookup's target goes with its operator: dropped when the row stops being a lookup. */
  const clearReference = () => {
    if (form.getValues(referencePath)) form.setValue(referencePath, undefined, { shouldValidate: true });
  };

  /**
   * Left operand, Right operand and Operator are each a plain list of
   * fixed options, so picking one is a single click on a popover instead
   * of clicking the chip open, then clicking the Select trigger it reveals.
   */
  const pickSource = (value: string) => {
    form.setValue(path("source"), value, { shouldValidate: true });
    form.setValue(path("field"), "", { shouldValidate: true });
    form.setValue(path("operator"), "", { shouldValidate: true });
    form.setValue(path("compareSource"), "", {
      shouldValidate: true,
    });
    form.setValue(path("compareValue"), "", {
      shouldValidate: true,
    });
    clearReference();
    openCellFor("field");
  };

  const pickField = (value: string) => {
    form.setValue(path("field"), value, {
      shouldValidate: true,
    });
    const newCategory = getLeftFieldCategory(source, value);
    const allowedOperators = newCategory ? OPERATORS_BY_CATEGORY[newCategory] : null;
    const currentOperator = form.getValues(path("operator"));
    if (allowedOperators && currentOperator && !allowedOperators.includes(currentOperator)) {
      form.setValue(path("operator"), "", {
        shouldValidate: true,
      });
    }
    form.setValue(path("compareSource"), "", {
      shouldValidate: true,
    });
    form.setValue(path("compareValue"), "", {
      shouldValidate: true,
    });
    clearReference();
    openCellFor(null);
  };

  const pickOperator = (value: string) => {
    const wasIn = IN_OPERATORS.includes(operatorValue);
    const willBeIn = IN_OPERATORS.includes(value);
    const willBeLookup = CROSS_SCHEMA_OPERATOR_KEYS.includes(value);
    form.setValue(path("operator"), value, {
      shouldValidate: true,
    });
    // Exists in <-> doesn't exist in keeps the target; any other operator drops it.
    if (!willBeLookup) clearReference();
    if (
      NULL_OPERATORS.includes(value) ||
      ["REGEX", "START_WITH", "END_WITH"].includes(value) ||
      willBeLookup
    ) {
      form.setValue(path("compareSource"), "", {
        shouldValidate: true,
      });
      form.setValue(path("compareValue"), "", {
        shouldValidate: true,
      });
    } else if (wasIn !== willBeIn) {
      form.setValue(path("compareValue"), "", {
        shouldValidate: true,
      });
    }
    // Never auto-opens compareSource: chaining straight from one
    // popover into another within the same interaction is unreliable
    // (two Radix popover layers racing to open/close together). Once
    // reachable it shows as a plain "Not set" chip — one more click
    // opens it, same as any other popover column.
    openCellFor(["REGEX", "START_WITH", "END_WITH"].includes(value) ? "compareValue" : null);
  };

  const pickCompareSource = (value: string) => {
    form.setValue(path("compareSource"), value, {
      shouldValidate: true,
    });
    form.setValue(path("compareValue"), "", {
      shouldValidate: true,
    });
    // A one-value dropdown is a popover of its own: not opened from inside this popover's
    // pick, for the reason given in pickOperator.
    const opensDropdown =
      value === RULE_SOURCE_TYPES.STATIC_VALUE && staticOptions.length > 0 && !isInOp;
    openCellFor(opensDropdown ? null : "compareValue");
  };

  const pickCompareValue = (value: string) => {
    form.setValue(path("compareValue"), value, {
      shouldValidate: true,
    });
    openCellFor(null);
  };

  /**
   * The popover-driven chip shared by source, operator and compareSource.
   * Stays mounted (just with its trigger disabled) rather than appearing
   * only once the column becomes reachable — a Popover that is inserted
   * into the tree already `open` (the instant a pick advances to it) can
   * mount before its own positioning is ready, so it never shows.
   */
  const renderOptionsChip = (
    cell: (typeof cellDefs)[number],
    options: { value: string; label: string }[],
    onPick: (value: string) => void,
    lookupOptions: PolicyReferenceOperatorOption[] = [],
  ) => {
    const isFilled = Boolean(cell.label);
    const disabled = !cell.reachable;
    const setLabel = isFilled ? cell.label : t("RULE_CONDITION_ROW.SET_TITLE", { title: cell.title });

    return (
      <Popover
        key={cell.key}
        open={!disabled && isCellActive(cell.key)}
        onOpenChange={(open) => {
          // Guarded against the ref, not the closed-over `openCell`: a
          // stale dismiss signal for a popover a pick already advanced
          // past (operator -> compareSource, both inside one click) must
          // not clobber that newer state — see the state declaration.
          const stillActive =
            openCellRef.current?.ruleId === ruleId && openCellRef.current.key === cell.key;
          if (!open && stillActive) openCellFor(null);
        }}
      >
        <PopoverTrigger asChild>
          <button
            type="button"
            disabled={disabled}
            aria-label={disabled ? undefined : setLabel}
            aria-hidden={disabled || undefined}
            onClick={() => openCellFor(cell.key)}
            title={disabled ? undefined : t("RULE_CONDITION_ROW.EDIT_KEY", { key: cell.key })}
            className={cn(
              "flex h-8 min-w-0 max-w-full items-center justify-center truncate rounded-md border px-3 text-center text-xs font-semibold transition-colors",
              disabled
                ? "cursor-not-allowed border-dashed border-border/40 text-muted-foreground/40"
                : isFilled
                  ? // Every filled chip in a rule looks the same, whichever column it is.
                    "border-border/70 bg-muted/70 text-foreground hover:bg-muted"
                  : "border-dashed border-border/50 bg-background text-muted-foreground hover:bg-muted/30",
            )}
          >
            <span className="block truncate">{isFilled ? cell.label : t(RULE_CONDITION_ROW_NOT_SET)}</span>
          </button>
        </PopoverTrigger>
        <PopoverContent className={cn("p-0", lookupOptions.length > 0 ? "w-64" : "w-52")} align="start">
          <Command>
            <CommandList>
              <CommandGroup>
                {options.map((option) => (
                  <CommandItem key={option.value} onSelect={() => onPick(option.value)}>
                    {option.label}
                  </CommandItem>
                ))}
              </CommandGroup>
              {lookupOptions.length > 0 && (
                <PolicyReferenceOperatorGroup
                  heading={t("RULE_CONDITION_ROW.ANOTHER_SCHEMA")}
                  options={lookupOptions}
                  onPick={onPick}
                />
              )}
            </CommandList>
          </Command>
        </PopoverContent>
      </Popover>
    );
  };

  const renderCellEditor = (key: RuleCellKey) => {
    if (key === "field") {
      return (
        <FormField
          control={form.control}
          name={path("field")}
          render={({ field }) =>
            isStaticValue ? (
              <Input
                className="h-9 w-full min-w-0 rounded-md px-3 text-xs"
                placeholder={t("RULE_CONDITION_ROW.ENTER_VALUE")}
                value={field.value}
                onChange={field.onChange}
                onBlur={() => openCellFor(field.value ? "operator" : null)}
                autoFocus
              />
            ) : (
              <Select
                value={field.value || undefined}
                onValueChange={(value) => {
                  field.onChange(value);
                  const newCategory = getLeftFieldCategory(source, value);
                  const allowedOperators = newCategory ? OPERATORS_BY_CATEGORY[newCategory] : null;
                  const currentOperator = form.getValues(path("operator"));
                  if (
                    allowedOperators &&
                    currentOperator &&
                    !allowedOperators.includes(currentOperator)
                  ) {
                    form.setValue(path("operator"), "", {
                      shouldValidate: true,
                    });
                  }
                  form.setValue(path("compareSource"), "", {
                    shouldValidate: true,
                  });
                  form.setValue(path("compareValue"), "", {
                    shouldValidate: true,
                  });
                  // Not auto-opened, same reasoning as the operator ->
                  // compareSource handoff below.
                  openCellFor(null);
                }}
              >
                <SelectTrigger className="h-9 w-full min-w-0 rounded-md px-3 text-xs">
                  <SelectValue placeholder={t("RULE_CONDITION_ROW.SELECT_FIELD")} />
                </SelectTrigger>
                <SelectContent>
                  {fieldOptions.map((option) => (
                    <SelectItem key={option.value} value={option.value}>
                      {option.label}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            )
          }
        />
      );
    }

    return (
      <FormField
        control={form.control}
        name={path("compareValue")}
        render={({ field }) => {
          if (isDirectValueOp) {
            const suffixOrPrefixPlaceholder =
              operatorValue === "START_WITH"
                ? t("RULE_CONDITION_ROW.ENTER_PREFIX")
                : t("RULE_CONDITION_ROW.ENTER_SUFFIX");
            const placeholder =
              operatorValue === "REGEX" ? t("RULE_CONDITION_ROW.ENTER_REGEX_PATTERN") : suffixOrPrefixPlaceholder;
            return (
              <Input
                className="h-9 w-full min-w-0 rounded-md px-3 text-xs"
                placeholder={placeholder}
                value={field.value}
                onChange={field.onChange}
                onBlur={() => openCellFor(null)}
                autoFocus
              />
            );
          }

          if (isInOp && isStaticDropdown) {
            return renderMultiSelect(
              staticOptions.map((option) => ({ value: option, label: option })),
              t("RULE_CONDITION_ROW.SELECT_VALUES"),
              field.onChange,
            );
          }

          if (isInOp && isCompareStatic) {
            return renderStaticInput(field.value, field.onChange, true);
          }

          if (isInOp && !isCompareStatic && compareSource) {
            return renderMultiSelect(compareFieldOptions, t("RULE_CONDITION_ROW.SELECT_FIELDS"), field.onChange);
          }

          return isCompareStatic ? (
            renderStaticInput(field.value, field.onChange, false)
          ) : (
            <Select
              value={field.value || undefined}
              onValueChange={(value) => {
                field.onChange(value);
                openCellFor(null);
              }}
            >
              <SelectTrigger className="h-9 w-full min-w-0 rounded-md px-3 text-xs">
                <SelectValue placeholder={t("RULE_CONDITION_ROW.SELECT_FIELD")} />
              </SelectTrigger>
              <SelectContent>
                {compareFieldOptions.map((option) => (
                  <SelectItem key={option.value} value={option.value}>
                    {option.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          );
        }}
      />
    );
  };

  /** Several values ticked from a list: In / Not in over fields, or over a property's Enum values. */
  const renderMultiSelect = (
    options: { value: string; label: string }[],
    placeholder: string,
    onChange: (value: string) => void,
  ) => (
    <Popover>
      <PopoverTrigger asChild>
        <button
          type="button"
          className="flex h-9 w-full min-w-0 items-center justify-between rounded-md border border-input bg-background px-3 text-xs"
        >
          <span className="truncate text-left">
            {selectedInValues.length > 0 ? selectedInValues.join(", ") : placeholder}
          </span>
          <ChevronDown className="ml-1 h-3.5 w-3.5 shrink-0 opacity-50" />
        </button>
      </PopoverTrigger>
      <PopoverContent className="w-52 p-0" align="start">
        <Command>
          <CommandList>
            <CommandGroup>
              {options.map((option) => {
                const selected = selectedInValues.includes(option.value);
                return (
                  <CommandItem
                    key={option.value}
                    onSelect={() => {
                      const updated = selected
                        ? selectedInValues.filter((value) => value !== option.value)
                        : [...selectedInValues, option.value];
                      onChange(updated.join(","));
                    }}
                  >
                    <div
                      className={cn(
                        "mr-2 flex h-4 w-4 items-center justify-center rounded-sm border border-primary",
                        selected
                          ? "bg-primary text-primary-foreground"
                          : "opacity-50 [&_svg]:invisible",
                      )}
                    >
                      <CheckIcon className="h-4 w-4" />
                    </div>
                    <span>{option.label}</span>
                  </CommandItem>
                );
              })}
            </CommandGroup>
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  );

  /**
   * A typed static value: a UTC date-time picker for a DateTime property (one value), else a text
   * box with the expected form named at its right ("whole number", "numbers, comma-separated").
   */
  const renderStaticInput = (value: string, onChange: (value: string) => void, isList: boolean) => {
    if (valueSpec.kind === "date" && !isList) {
      return (
        <div className="relative flex items-center">
          <Input
            type="datetime-local"
            aria-label={t("RULE_CONDITION_ROW.DATE_AND_TIME_UTC")}
            className="h-9 w-full min-w-0 rounded-md px-3 pr-12 font-mono text-xs [color-scheme:light] dark:[color-scheme:dark]"
            value={toDateInput(value)}
            onChange={(e) => onChange(fromDateInput(e.target.value))}
            onBlur={() => openCellFor(null)}
            autoFocus
          />
          <span className="pointer-events-none absolute right-3 text-[11px] text-muted-foreground">
            {t("RULE_CONDITION_ROW.UTC")}
          </span>
        </div>
      );
    }

    const describeHint = (): string => {
      if (valueSpec.kind === "int") {
        return isList ? t("RULE_CONDITION_ROW.HINT_WHOLE_NUMBERS_LIST") : t("RULE_CONDITION_ROW.HINT_WHOLE_NUMBER");
      }
      if (valueSpec.kind === "float") {
        return isList ? t("RULE_CONDITION_ROW.HINT_NUMBERS_LIST") : t("RULE_CONDITION_ROW.HINT_NUMBER");
      }
      return valueSpec.kind === "date" ? t("RULE_CONDITION_ROW.HINT_DATES_LIST") : "";
    };
    const hint = describeHint();
    const isNumber = valueSpec.kind === "int" || valueSpec.kind === "float";

    return (
      <div className="relative flex items-center">
        <Input
          className={cn(
            "h-9 w-full min-w-0 rounded-md px-3 text-xs",
            hint && (isList ? "pr-48" : "pr-24"),
            isNumber && "font-mono",
            compareValueError && "border-destructive",
          )}
          placeholder={isList ? t("RULE_CONDITION_ROW.VALUES") : t("RULE_CONDITION_ROW.ENTER_VALUE")}
          inputMode={
            isNumber && !isList ? (valueSpec.kind === "int" ? "numeric" : "decimal") : undefined
          }
          aria-invalid={Boolean(compareValueError) || undefined}
          value={value}
          onChange={(e) => onChange(e.target.value)}
          onBlur={() => openCellFor(null)}
          autoFocus
        />
        {hint && (
          <span className="pointer-events-none absolute right-3 truncate text-[11px] text-muted-foreground">
            {hint}
          </span>
        )}
      </div>
    );
  };

  // Roles / users: the chip is the picker, like the other option chips — one
  // click opens the list, no editor step in between.
  const renderPrincipalChip = (cell: (typeof cellDefs)[number]) => {
    return (
      <PrincipalSelector
        key={cell.key}
        variant="chip"
        entity={leftField === "roles" ? "role" : "user"}
        userValueField={leftField === "email" ? "email" : "itemId"}
        projectKey={projectKey}
        value={compareValue}
        onChange={(next) =>
          form.setValue(path("compareValue"), next, {
            shouldValidate: true,
            shouldDirty: true,
          })
        }
        multiple
      />
    );
  };

  // A cell that is not yet reachable, open in its editor, or a chip that opens it.
  const renderCellChip = (cell: (typeof cellDefs)[number]) => {
    if (!cell.reachable) {
      return (
        <div
          key={cell.key}
          aria-hidden="true"
          className="flex h-8 min-w-0 max-w-full items-center justify-center truncate rounded-md border border-dashed border-border/40 px-3 text-center text-xs text-muted-foreground/40"
        >
          {t(RULE_CONDITION_ROW_NOT_SET)}
        </div>
      );
    }

    if (isCellActive(cell.key)) {
      return (
        <div key={cell.key} className="min-w-36 flex-1 rounded-md bg-muted/30 p-1">
          {renderCellEditor(cell.key)}
        </div>
      );
    }

    // Only "field" and "compareValue" reach here — their editor
    // shape varies too much (input, select, popover multi-select,
    // the principal selector) for a single shared popover.
    const isFilled = Boolean(cell.label);

    return (
      <button
        key={cell.key}
        type="button"
        aria-label={isFilled ? cell.label : t("RULE_CONDITION_ROW.SET_TITLE", { title: cell.title })}
        onClick={() => openCellFor(cell.key)}
        title={t("RULE_CONDITION_ROW.EDIT_KEY", { key: cell.key })}
        className={cn(
          "flex h-8 min-w-0 max-w-full items-center justify-center truncate rounded-md border px-3 text-center text-xs font-semibold transition-colors",
          isFilled
            ? "border-border/70 bg-muted/70 text-foreground hover:bg-muted"
            : "border-dashed border-border/50 bg-background text-muted-foreground hover:bg-muted/30",
        )}
      >
        <span className="block truncate">{isFilled ? cell.label : t(RULE_CONDITION_ROW_NOT_SET)}</span>
      </button>
    );
  };

  return (
    <Card
      ref={(el) => {
        if (el) rowRefs.current.set(ruleId, el);
        else rowRefs.current.delete(ruleId);
      }}
      className="rounded-lg border border-border/60 bg-background p-3 shadow-none"
    >
      <span className="sr-only">{conditionLabel}</span>
      <div className="mb-2 flex items-center gap-2">
        <span className="text-[10.5px] font-semibold text-muted-foreground">{lead}</span>
        <div className="flex-1" />
        <Button
          type="button"
          variant="ghost"
          size="icon"
          className="h-6 w-6 shrink-0 rounded-md text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
          aria-label={t("RULE_CONDITION_ROW.REMOVE_RULE")}
          onClick={onRemove}
        >
          <X className="h-3.5 w-3.5" strokeWidth={2.25} />
        </Button>
      </div>
      <div
        className="flex flex-wrap items-center gap-1.5"
        aria-label={t("RULE_CONDITION_ROW.CONDITIONLABEL_EXPRESSION", { conditionLabel })}
      >
        {cellDefs.map((cell) => {
          if (!cell.applicable) return null;

          // Operand/operator columns are a fixed option list opened
          // with a single click on a popover — renderOptionsChip
          // handles the "not reachable yet" (disabled) state itself,
          // so its Popover stays mounted rather than appearing only
          // once the column opens.
          if (cell.key === "source") {
            return renderOptionsChip(cell, ruleSourceOptions, pickSource);
          }
          if (cell.key === "operator") {
            return renderOptionsChip(cell, filteredOperators, pickOperator, lookupOperators);
          }
          if (cell.key === "compareSource") {
            return renderOptionsChip(cell, filteredCompareSourceOptions, pickCompareSource);
          }
          if (cell.key === "field" && !isStaticValue) {
            return renderOptionsChip(cell, fieldOptions, pickField);
          }
          if (
            cell.key === "compareValue" &&
            !isDirectValueOp &&
            !isCompareStatic &&
            !showPrincipalSelector &&
            !isInOp
          ) {
            return renderOptionsChip(cell, compareFieldOptions, pickCompareValue);
          }
          // Boolean / Enum against one static value: a dropdown, like the operator chip.
          if (cell.key === "compareValue" && isStaticDropdown && !isInOp) {
            return renderOptionsChip(
              cell,
              staticOptions.map((option) => ({ value: option, label: option })),
              pickCompareValue,
            );
          }

          if (cell.key === "compareValue" && showPrincipalSelector) {
            return renderPrincipalChip(cell);
          }


          return renderCellChip(cell);
        })}
      </div>
      {compareValueError && (
        <p role="alert" className="mt-1.5 text-xs text-destructive">
          {compareValueError}
        </p>
      )}
      {isLookupOp && (
        <div className="mt-3 flex flex-col gap-2 border-t border-border/40 pt-3">
          {/* A stored lookup the platform doesn't allow yet can't be changed, only removed. */}
          <fieldset disabled={isLookupLocked} className="m-0 min-w-0 border-0 p-0 disabled:opacity-60">
            <PolicyReferenceCondition
              value={reference}
              leftFieldType={leftFieldType}
              schemas={lookupSchemas}
              isSystemPolicy={crossSchema.isSystemPolicy}
              onTargetSearch={setTargetSearch}
              onChange={(next) =>
                form.setValue(referencePath, next as IPolicyReference, {
                  shouldValidate: true,
                  shouldDirty: true,
                })
              }
            />
          </fieldset>
          {isLookupLocked && (
            <p role="alert" className="flex items-start gap-1.5 text-[11px] leading-relaxed text-warning-800 dark:text-warning-500">
              <AlertTriangle className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
              <span>{t("RULE_CONDITION_ROW.LOOKUP_LOCKED")}</span>
            </p>
          )}
          {referenceError && (
            <p role="alert" className="text-xs text-destructive">
              {referenceError}
            </p>
          )}
        </div>
      )}
    </Card>
  );
};
