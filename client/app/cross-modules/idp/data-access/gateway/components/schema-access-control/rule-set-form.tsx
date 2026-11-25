"use client";

import { Button } from "@/components/ui-kits/button/button";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { Input } from "@/components/ui-kits/input/input";
import { PolicyReferenceNote } from "@/components/policy-reference/policy-reference-note";
import {
  hasLookupRule,
  lookupReferences,
  policyReferenceBlock,
  type PolicyReferenceTargetSchema,
} from "@/components/policy-reference/policy-reference.model";
import {
  CROSS_SCHEMA_OPERATOR_KEYS,
  getAuthAttributeName,
  isAuthAttributeField,
  NULL_OPERATORS,
  POLICY_OPERATION,
  POLICY_TYPE,
  RULE_SOURCE_TYPES,
  type CrossSchemaAccessLevel,
} from "@blocks-idp/data-access/gateway/constants/schema-access-control";
import type { PresetRuleSet } from "@blocks-idp/data-access/gateway/utils/access-presets";
import { gt, lazyLabels } from "@blocks-idp/data-access/gateway/utils/gateway-i18n";
import type {
  ICreatePolicyPayload,
  IPolicyItem,
  IPolicyReference,
  IUpdatePolicyPayload,
} from "@blocks-idp/data-access/gateway/models/data-service";
import {
  createBlankGroup,
  createBlankRule,
  formGroupToPolicyGroup,
  policyGroupToFormGroup,
  type RuleGroupValues,
  type RuleSetFormValues,
} from "@blocks-idp/data-access/gateway/utils/schema-access-control.utils";
import { StatusSnackbar } from "../primitives";
import type { TransientStatus } from "@blocks-idp/data-access/gateway/hooks/use-transient-status";
import { cn } from "@/lib/utils";
import { zodResolver } from "@hookform/resolvers/zod";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { ChevronLeft, Plus, SquarePlus } from "lucide-react";
import { useMemo, useRef, useState } from "react";
import { type Resolver, useFieldArray, useForm } from "react-hook-form";
import { z } from "zod";
import {
  createRuleBuilderHelpers,
  useFocusNewRow,
  type RuleBuilderContext,
  type RuleCellKey,
  type SchemaField,
} from "./rule-condition-row";
import { RuleGroupChildren } from "./rule-group-editor";

const ATTRIBUTE_NAME_PATTERN = /^[A-Za-z_]\w*$/;

const createRuleRowSchema = () =>
  z
    .object({
      source: z.string().min(1, gt("RULE_SET_FORM.ERROR_SOURCE_REQUIRED")),
      field: z.string().min(1, gt("RULE_SET_FORM.ERROR_FIELD_REQUIRED")),
      operator: z.string().min(1, gt("RULE_SET_FORM.ERROR_OPERATOR_REQUIRED")),
      compareSource: z.string().default(""),
      compareValue: z.string().default(""),
      // Kept, not stripped: only a lookup row has one, and the server checks its WHERE box.
      // Taken as stored (target, field, WHERE box); the lookup branch below says what is missing.
      reference: z.custom<IPolicyReference>((value) => typeof value === "object" && value !== null).optional(),
    })
    .superRefine((data, ctx) => {
      // An access attribute is `attributes.<name>`; the name must be typed and a plain identifier.
      if (
        isAuthAttributeField(data.field) &&
        !ATTRIBUTE_NAME_PATTERN.test(getAuthAttributeName(data.field))
      ) {
        ctx.addIssue({
          code: "custom",
          message: gt("RULE_SET_FORM.ERROR_ATTRIBUTE_NAME_REQUIRED"),
          path: ["field"],
        });
      }
      if (NULL_OPERATORS.includes(data.operator)) return;

      // A lookup has no right side; it needs a schema to look into and a field to match.
      if (CROSS_SCHEMA_OPERATOR_KEYS.includes(data.operator)) {
        if (!data.reference?.schemaName) {
          ctx.addIssue({
            code: "custom",
            message: gt("RULE_SET_FORM.ERROR_LOOKUP_TARGET_REQUIRED"),
            path: ["reference"],
          });
        } else if (!data.reference.fieldName) {
          ctx.addIssue({
            code: "custom",
            message: gt("RULE_SET_FORM.ERROR_LOOKUP_FIELD_REQUIRED"),
            path: ["reference"],
          });
        }
        return;
      }

      if (
        data.compareSource === RULE_SOURCE_TYPES.AUTH &&
        isAuthAttributeField(data.compareValue) &&
        !ATTRIBUTE_NAME_PATTERN.test(getAuthAttributeName(data.compareValue))
      ) {
        ctx.addIssue({
          code: "custom",
          message: gt("RULE_SET_FORM.ERROR_ATTRIBUTE_NAME_REQUIRED"),
          path: ["compareValue"],
        });
      }

      const directValueOps = ["REGEX", "START_WITH", "END_WITH"];
      if (directValueOps.includes(data.operator)) {
        if (!data.compareValue) {
          ctx.addIssue({
            code: "custom",
            message: gt("RULE_SET_FORM.ERROR_VALUE_REQUIRED"),
            path: ["compareValue"],
          });
        }
        return;
      }

      if (!data.compareSource) {
        ctx.addIssue({
          code: "custom",
          message: gt("RULE_SET_FORM.ERROR_COMPARE_SOURCE_REQUIRED"),
          path: ["compareSource"],
        });
      }
      if (!data.compareValue) {
        ctx.addIssue({
          code: "custom",
          message: gt("RULE_SET_FORM.ERROR_COMPARE_VALUE_REQUIRED"),
          path: ["compareValue"],
        });
      }
    });

/**
 * A group needs something inside it. The server evaluates an empty group to
 * false, so an AND parent holding one would deny everyone — better to refuse
 * it here than to save a rule set that quietly grants nothing.
 */
const groupHasContent = (group: { rules: unknown[]; nestedGroups: unknown[] }) =>
  group.rules.length + group.nestedGroups.length > 0;

const createLogicalOperatorSchema = () =>
  z.enum(["AND", "OR"], {
    error: (issue) =>
      issue.input === undefined ? gt("RULE_SET_FORM.ERROR_RELATION_REQUIRED") : undefined,
  });

const createRuleGroupSchema = (): z.ZodType<RuleGroupValues, unknown> =>
  z
    .object({
      logicalOperator: createLogicalOperatorSchema(),
      rules: z.array(createRuleRowSchema()),
      nestedGroups: z.array(z.lazy(() => createRuleGroupSchema())),
    })
    .refine(groupHasContent, {
      message: gt("RULE_SET_FORM.ERROR_GROUP_NEEDS_RULE"),
      path: ["rules"],
    });

/** Built when the form renders, so the messages follow the language in use. */
const createRuleSetSchema = () =>
  z
    .object({
      name: z.string().trim().min(1, gt("RULE_SET_FORM.ERROR_NAME_REQUIRED")),
      logicalOperator: createLogicalOperatorSchema(),
      rules: z.array(createRuleRowSchema()),
      nestedGroups: z.array(createRuleGroupSchema()),
    })
    .refine(groupHasContent, {
      message: gt("RULE_SET_FORM.ERROR_RULE_REQUIRED"),
      path: ["rules"],
    });

/** The verb shown under the title, e.g. "Order · Update". */
const OPERATION_LABEL: Record<number, string> = lazyLabels({
  [POLICY_OPERATION.READ]: "RULE_SET_FORM.OPERATION_READ",
  [POLICY_OPERATION.CREATE]: "common:CREATE",
  [POLICY_OPERATION.UPDATE]: "common:UPDATE",
  [POLICY_OPERATION.DELETE]: "common:DELETE",
  [POLICY_OPERATION.ALL]: "common:ALL",
});

interface RuleSetFormProps {
  onCancel?: () => void;
  schemaFields?: SchemaField[];
  schemaName: string;
  schemaId: string;
  operation: number;
  fieldNames: string[];
  editingPolicy?: IPolicyItem;
  level: "row" | "column";
  /**
   * Starting values from a preset. It fills the form rather than saving, so the
   * rules are reviewed before they grant anything, and so presets and the form
   * share one payload builder. Ignored while editing an existing set.
   */
  seed?: PresetRuleSet;
  /**
   * Hands the built payload back to the parent instead of sending it — this
   * form doesn't call the create/update API itself. The parent sends it
   * straight away (first saving a pending access-level change, if there is
   * one, so the rule always lands against the right tier).
   */
  onStage: (staged: {
    payload: ICreatePolicyPayload | IUpdatePolicyPayload;
    isEditMode: boolean;
  }) => void;
  /** True while `onStage` has the save in flight. */
  isSubmitting?: boolean;
  /** The parent's most recent save result, shown in this footer's status
   *  slot instead of a toast — see `useTransientStatus`. */
  status?: TransientStatus | null;
  /**
   * The platform's switch for "exists in another schema" rules; Off until the server says otherwise. These are
   * system schemas, so the operators need AllSchemas.
   */
  crossSchemaAccessLevel?: CrossSchemaAccessLevel;
  /** The schemas a lookup may look into (the system entities); undefined while loading. */
  referenceSchemas?: readonly PolicyReferenceTargetSchema[];
}

export const RuleSetForm = ({
  onCancel,
  schemaFields = [],
  schemaName,
  schemaId,
  operation,
  fieldNames,
  editingPolicy,
  level,
  seed,
  onStage,
  isSubmitting = false,
  status = null,
  crossSchemaAccessLevel = "Off",
  referenceSchemas,
}: RuleSetFormProps) => {
  const { t, language } = useT("os.idp.gateway");
  const projectKey = useProjectStore().selectedProject?.tenantId || "";

  const isEditMode = !!editingPolicy;

  // The messages are read when the schema is built, so rebuild it on a language change.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const ruleSetSchema = useMemo(() => createRuleSetSchema(), [language]);
  const form = useForm<RuleSetFormValues>({
    resolver: zodResolver(ruleSetSchema) as Resolver<RuleSetFormValues>,
    mode: "onChange",
    defaultValues: {
      name: editingPolicy?.policyName ?? seed?.name ?? "",
      ...(editingPolicy
        ? policyGroupToFormGroup(editingPolicy.ruleGroup)
        : {
            logicalOperator: seed?.logicalOperator ?? "AND",
            rules: seed?.rules ?? [],
            nestedGroups: [],
          }),
    },
  });

  const { fields, append, remove } = useFieldArray({
    control: form.control,
    name: "rules",
  });
  const {
    fields: groupFields,
    append: appendGroup,
    remove: removeGroup,
  } = useFieldArray({
    control: form.control,
    name: "nestedGroups",
  });

  /**
   * Which condition row + column is currently showing its editor instead of
   * its filled/"Not set" chip. One piece of state rather than a hook per row,
   * since rows are rendered from a .map() and hooks can't live inside a loop.
   *
   * `openCellRef` mirrors it synchronously (updated the instant it changes,
   * not after React's next render). A popover-to-popover handoff — clicking
   * compareSource's trigger while operator's is still open — fires two
   * `onOpenChange` calls inside the SAME click: our own (advancing to
   * compareSource) and Radix's dismiss layer for operator, which sees that
   * click as "outside" and asks to close. Both land in one React batch, so
   * whichever runs last wins — and operator's dismiss handler still closes
   * over the pre-click `openCell`, so its "am I still the active cell?" guard
   * reads stale and fires anyway, clobbering the advance. Reading the ref
   * instead of the closed-over state keeps that guard correct mid-event.
   */
  const [openCell, setOpenCell] = useState<{ ruleId: string; key: RuleCellKey } | null>(null);
  const openCellRef = useRef(openCell);
  const setOpenCellSynced = (value: typeof openCell) => {
    openCellRef.current = value;
    setOpenCell(value);
  };

  /** One blank row. The literal was written out at both Add Rule triggers. */
  const addRule = () => append(createBlankRule());

  /** Condition row elements, keyed by their stable field id — see `useFocusNewRow`. */
  const rowRefs = useRef<Map<string, HTMLDivElement>>(new Map());
  useFocusNewRow(fields, rowRefs);

  /** Whether the "Another schema" operators can be used in this set, and if not why. */
  const crossSchemaBlock = policyReferenceBlock({
    level: crossSchemaAccessLevel,
    isSystemPolicy: true,
    // New rule sets are always allow; only a stored deny set (e.g. imported) is one.
    isDenyPolicy: editingPolicy?.isAllowPolicy === false,
  });

  /** The option lists and type rules every condition row picks from, root or nested. */
  const ruleBuilderCtx: RuleBuilderContext = {
    ...createRuleBuilderHelpers(schemaFields, schemaName),
    projectKey,
    crossSchema: {
      block: crossSchemaBlock,
      schemas: referenceSchemas,
      isSystemPolicy: true,
    },
    openCell,
    setOpenCellSynced,
    openCellRef,
    rowRefs,
  };

  const onSubmit = (values: RuleSetFormValues) => {
    const ruleGroup = formGroupToPolicyGroup(values);

    if (isEditMode && editingPolicy?.itemId) {
      const payload: IUpdatePolicyPayload = {
        itemId: editingPolicy.itemId,
        policyName: values.name,
        policyDescription: editingPolicy.policyDescription ?? "Generated from Rule Builder",
        policyType: level === "row" ? POLICY_TYPE.ROW : POLICY_TYPE.COLUMN,
        operation,
        schemaName,
        schemaId,
        fieldNames: editingPolicy.fieldNames,
        ruleGroup,
        priority: editingPolicy.priority,
        isAllowPolicy: editingPolicy.isAllowPolicy,
        projectKey,
      };
      onStage({ payload, isEditMode: true });
    } else {
      const payload: ICreatePolicyPayload = {
        policyName: values.name,
        policyDescription: "Generated from Rule Builder",
        policyType: level === "row" ? POLICY_TYPE.ROW : POLICY_TYPE.COLUMN,
        operation,
        schemaName,
        schemaId,
        fieldNames,
        ruleGroup,
        priority: 1,
        isAllowPolicy: true,
        projectKey,
      };
      onStage({ payload, isEditMode: false });
    }
  };

  const submitRuleSet = form.handleSubmit(onSubmit);

  const ruleTree = { rules: form.watch("rules"), nestedGroups: form.watch("nestedGroups") };
  const isLookupRow = (rule: { operator: string }) => CROSS_SCHEMA_OPERATOR_KEYS.includes(rule.operator);
  /** The lookups this set makes, one note per schema looked into (PD4). */
  const lookups = lookupReferences(ruleTree, isLookupRow);
  /**
   * A stored lookup the platform doesn't allow yet: the server refuses the whole set while it is there, so Save
   * waits until it is removed (the row says so too).
   */
  const isBlockedByLookup = crossSchemaBlock === "level" && hasLookupRule(ruleTree, isLookupRow);

  return (
    <div className="flex min-h-0 w-full flex-1 flex-col">
      <Form {...form}>
        <form
          onSubmit={(e) => {
            // Schema structure wraps the page in <form>; drawer portals can still leave edge cases
            // where submit bubbles or implicit submit targets the wrong form — keep policy saves isolated.
            e.preventDefault();
            e.stopPropagation();
            if (!isBlockedByLookup) void submitRuleSet(e);
          }}
          className="flex min-h-0 flex-1 flex-col"
        >
          {/* Everything but the footer scrolls in its own region, bounded by
              the flex column above. A `position: sticky` footer here would
              only sit flush with the last rule when there's nothing to
              scroll — sticky never reaches for the bottom of unused space,
              it just holds position once you'd otherwise scroll past it. */}
          <div className="min-h-0 flex-1 space-y-4 overflow-y-auto">
            <div className="flex items-center gap-2.5 border-b border-border/40 pb-3.5 pt-1">
              <Button
                type="button"
                variant="ghost"
                size="icon"
                aria-label={t("RULE_SET_FORM.BACK_ARIA")}
                className="h-7 w-7 shrink-0 text-muted-foreground"
                disabled={isSubmitting}
                onClick={onCancel}
              >
                <ChevronLeft className="h-4 w-4" />
              </Button>
              <div className="min-w-0 flex-1">
                <p className="text-[13.5px] font-semibold text-foreground">
                  {isEditMode ? t("RULE_SET_FORM.TITLE_EDIT") : t("RULE_SET_FORM.TITLE_NEW")}
                </p>
                <p className="mt-0.5 text-[11.5px] text-muted-foreground">
                  {schemaName} · {OPERATION_LABEL[operation] ?? ""}
                </p>
              </div>
            </div>

            <FormField
              name="name"
              control={form.control}
              render={({ field }) => (
                <FormItem className="space-y-1.5">
                  <FormLabel className="text-[10px] font-semibold uppercase tracking-[0.09em] text-muted-foreground">
                    {t("RULE_SET_FORM.NAME_LABEL")}
                  </FormLabel>
                  <FormControl>
                    <Input
                      className="h-9"
                      placeholder={t("RULE_SET_FORM.NAME_PLACEHOLDER")}
                      {...field}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />

            <section>
              <FormField
                control={form.control}
                name="logicalOperator"
                render={({ field }) => (
                  <FormItem className="mb-3 space-y-1">
                    <div className="flex items-center gap-2.5">
                      <span className="text-[10px] font-semibold uppercase tracking-[0.09em] text-muted-foreground">
                        {t("RULE_SET_FORM.RULES")}
                      </span>
                      <FormControl>
                        <div
                          role="radiogroup"
                          aria-label={t("RULE_SET_FORM.RELATIONS_ARIA")}
                          className="flex items-center gap-0.5 rounded-md border border-border/50 bg-background p-0.5"
                        >
                          {(
                            [
                              { value: "AND", label: t("RULE_SET_FORM.MATCH_ALL") },
                              { value: "OR", label: t("RULE_SET_FORM.MATCH_ANY") },
                            ] as const
                          ).map((option) => {
                            const isSelected = field.value === option.value;
                            return (
                              <label
                                key={option.value}
                                className={cn(
                                  "rounded-sm px-2.5 py-1 text-[11px] font-semibold transition-colors has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-ring",
                                  isSelected
                                    ? "bg-primary/15 text-primary"
                                    : "text-muted-foreground hover:text-foreground",
                                )}
                              >
                                <input
                                  type="radio"
                                  name={field.name}
                                  className="sr-only"
                                  aria-label={option.label}
                                  checked={isSelected}
                                  onChange={() => field.onChange(option.value)}
                                />
                                {option.label}
                              </label>
                            );
                          })}
                        </div>
                      </FormControl>
                      <div className="flex-1" />
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        aria-label={t("RULE_SET_FORM.ADD_RULE_ARIA")}
                        className="h-7 shrink-0 gap-1 px-2 text-xs font-semibold text-primary hover:text-primary"
                        onClick={addRule}
                      >
                        <Plus className="h-3.5 w-3.5" />
                        {t("RULE_SET_FORM.RULE")}
                      </Button>
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        aria-label={t("RULE_SET_FORM.ADD_GROUP_ARIA")}
                        className="h-7 shrink-0 gap-1 px-2 text-xs font-semibold text-primary hover:text-primary"
                        onClick={() => appendGroup(createBlankGroup())}
                      >
                        <SquarePlus className="h-3.5 w-3.5" />
                        {t("RULE_SET_FORM.GROUP")}
                      </Button>
                    </div>
                    <FormMessage />
                  </FormItem>
                )}
              />

              {fields.length === 0 && groupFields.length === 0 ? (
                <p className="py-4 text-center text-sm text-muted-foreground">
                  {t("RULE_SET_FORM.EMPTY_RULES")}
                </p>
              ) : (
                <RuleGroupChildren
                  path=""
                  depth={1}
                  ctx={ruleBuilderCtx}
                  ruleFields={fields}
                  groupFields={groupFields}
                  onRemoveRule={remove}
                  onRemoveGroup={removeGroup}
                />
              )}
              {lookups.map((reference) => (
                <PolicyReferenceNote
                  key={reference.schemaName}
                  reference={reference}
                  i18nModule="os.idp.gateway"
                  className="mt-3"
                />
              ))}
            </section>
          </div>

          {/* Always on screen below the scrollable content above, instead of
              at the end of the form's own content — on a rule set of any
              size, that used to mean scrolling past every rule to reach
              Save, and the view's own access-type footer was hidden while
              this form was open, leaving no visible action at all. One
              footer, both concerns. */}
          <div className="flex shrink-0 flex-col gap-2 border-t border-border/40 bg-card pt-3">
            <StatusSnackbar status={status} />
            <div className="flex items-center gap-2">
              <span className="min-w-0 flex-1 text-xs text-muted-foreground">
                {/* Sent the moment this is saved here — including the pending
                    access-level change first, if Custom was just picked — so
                    there's never a second, separate Save to remember. */}
                {isSubmitting
                  ? t("RULE_SET_FORM.SAVING")
                  : isBlockedByLookup
                    ? t("RULE_SET_FORM.SAVE_BLOCKED_BY_LOOKUP")
                    : t("RULE_SET_FORM.SAVES_IMMEDIATELY")}
              </span>
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={isSubmitting}
                onClick={onCancel}
              >
                {t("common:CANCEL")}
              </Button>
              <Button
                type="button"
                size="sm"
                disabled={!form.formState.isValid || isSubmitting || isBlockedByLookup}
                onClick={() => void submitRuleSet()}
              >
                {t("RULE_SET_FORM.SAVE_RULE_SET")}
              </Button>
            </div>
          </div>
        </form>
      </Form>
    </div>
  );
};
