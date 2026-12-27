"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Input } from "@/components/ui-kits/input/input";
import { ScrollArea } from "@/components/ui-kits/scroll-area/scroll-area";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { Pencil, Plus, Trash } from "lucide-react";
import { useState } from "react";
import { StatusSnackbar } from "../gateway/components/primitives";
import { useSavePlatformValidation } from "../gateway/hooks/use-configuration";
import { useTransientStatus } from "../gateway/hooks/use-transient-status";
import { RuleValueInputs } from "./rule-value-inputs";
import type { ISchemaFieldValidation } from "./rules.types";
import { serverMessage } from "./server-message";
import {
  VALIDATION_TYPE,
  checkRuleDraft,
  draftFromRule,
  formatRuleSummary,
  getAllowedValidationTypes,
  ruleFromDraft,
  ruleTypeLabel,
  type RuleDraft,
  type RuleVariableContext,
  type ValidationTypeValue,
} from "./validation-rules.util";
import { useCan } from "@/lib/feature-access/feature-access-context";

const I18N_MODULE = "os.idp.rules";

export interface ValidationPanelProps {
  schemaId: string;
  /** The property; a nested one by its dotted path, e.g. Read.Roles. */
  fieldName: string;
  fieldType: string;
  enumValues?: string[];
  /** The rules as the schema list had them. */
  initialRules: ISchemaFieldValidation[];
  /** The schema's name and properties, for comparison values like {{EmailTemplate.Name}}. */
  variables: RuleVariableContext;
  /** Replaces saving to the property: the bulk dialog keeps the list until it is applied. */
  onSave?: (rules: ISchemaFieldValidation[]) => Promise<void>;
  /** Heading of the rule list (default "Existing validations"). */
  listLabel?: string;
}

const LABEL_CLASS = "text-[11px] font-medium uppercase tracking-widest text-muted-foreground";

const newDraft = (fieldType: string): RuleDraft => ({
  type: getAllowedValidationTypes(fieldType)[0],
  value: "",
  secondaryValue: "",
  errorMessage: "",
  isActive: true,
});

/** One saved rule: its type, summary and message, with edit and delete. */
function RuleRow({
  rule,
  disabled,
  onEdit,
  onDelete,
}: Readonly<{
  rule: ISchemaFieldValidation;
  disabled: boolean;
  onEdit?: () => void;
  onDelete?: () => void;
}>) {
  const { t } = useT(I18N_MODULE);
  return (
    <div className="flex items-start justify-between gap-3 rounded-sm border border-border/40 bg-card px-4 py-3">
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <span className="w-fit rounded bg-primary/10 px-1.5 py-0.5 text-[10px] font-semibold uppercase tracking-wide text-primary">
          {ruleTypeLabel(rule.type)}
        </span>
        <p
          className={cn(
            "break-all text-sm text-foreground",
            rule.type === VALIDATION_TYPE.Regex && "font-mono",
          )}
        >
          {formatRuleSummary(rule)}
        </p>
        {rule.errorMessage && <p className="text-xs text-muted-foreground">{rule.errorMessage}</p>}
        {!rule.isActive && (
          <span className="w-fit text-xs text-muted-foreground">
            {t("VALIDATION_PANEL.INACTIVE")}
          </span>
        )}
      </div>
      <div className="flex shrink-0 gap-1">
        {onEdit && (
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className="h-7 w-7 text-muted-foreground hover:text-foreground"
            aria-label={t("VALIDATION_PANEL.EDIT_RULE", { type: ruleTypeLabel(rule.type) })}
            disabled={disabled}
            onClick={onEdit}
          >
            <Pencil className="h-3.5 w-3.5" />
          </Button>
        )}
        {onDelete && (
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className="h-7 w-7 text-muted-foreground hover:text-rose-500"
            aria-label={t("VALIDATION_PANEL.DELETE_RULE", { type: ruleTypeLabel(rule.type) })}
            disabled={disabled}
            onClick={onDelete}
          >
            <Trash className="h-3.5 w-3.5" />
          </Button>
        )}
      </div>
    </div>
  );
}

/** The form's save button: what it does now. */
function submitLabel(isPending: boolean, isEditing: boolean): string {
  if (isPending) return tStatic(I18N_MODULE, "VALIDATION_PANEL.SAVING");
  return tStatic(I18N_MODULE, isEditing ? "common:UPDATE" : "common:ADD");
}

/**
 * The Data Gateway's validation panel for a platform schema's property: the rules, an add/edit form,
 * delete. Every change saves the property's whole list, as the gateway does.
 */
export function ValidationPanel({
  schemaId,
  fieldName,
  fieldType,
  enumValues = [],
  initialRules,
  variables,
  onSave,
  listLabel,
}: Readonly<ValidationPanelProps>) {
  const { t } = useT(I18N_MODULE);
  const can = useCan();
  // SPEC37 Appendix B: changing a rule needs data-gateway::edit or data-access::manage; adding or
  // deleting one needs data-gateway::edit.
  const canChange = can("data-gateway", "edit") || can("data-access", "manage");
  const canAddOrDelete = can("data-gateway", "edit");
  const [rules, setRules] = useState<ISchemaFieldValidation[]>(initialRules);
  const [form, setForm] = useState<(RuleDraft & { editingIndex?: number }) | null>(null);
  const [touched, setTouched] = useState(false);
  const { status, setSuccess, setError } = useTransientStatus();
  const { mutateAsync: saveValidation, isPending } = useSavePlatformValidation();

  const isEditing = form?.editingIndex !== undefined;
  const hasOtherReference = rules.some(
    (r, i) => r.type === VALIDATION_TYPE.Reference && i !== form?.editingIndex,
  );
  const typeOptions = getAllowedValidationTypes(fieldType).filter(
    (type) => type !== VALIDATION_TYPE.Reference || !hasOtherReference,
  );
  const draftError = form ? checkRuleDraft(form, fieldType, variables) : null;

  const save = async (next: ISchemaFieldValidation[], message: string) => {
    try {
      await (onSave ? onSave(next) : saveValidation({ schemaId, fieldName, validations: next }));
      setRules(next);
      setForm(null);
      setTouched(false);
      setSuccess(message);
    } catch (error) {
      setError(serverMessage(error));
    }
  };

  const submit = () => {
    setTouched(true);
    if (!form || draftError) return;
    const rule = ruleFromDraft(form, fieldType);
    const next = isEditing
      ? rules.map((r, i) => (i === form.editingIndex ? rule : r))
      : [...rules, rule];
    void save(next, isEditing ? t("VALIDATION_PANEL.UPDATED") : t("VALIDATION_PANEL.ADDED"));
  };

  const update = (patch: Partial<RuleDraft>) => {
    setForm((previous) => (previous ? { ...previous, ...patch } : previous));
    setTouched(true);
  };

  return (
    <>
      <ScrollArea className="relative flex-1 overflow-auto">
        <div className="flex flex-col gap-5 p-6">
          <div className="flex flex-col gap-3">
            <p className={LABEL_CLASS}>{listLabel ?? t("VALIDATION_PANEL.EXISTING")}</p>
            {rules.length === 0 ? (
              <div className="flex items-center justify-center rounded-sm border border-dashed border-border/60 bg-muted/10 py-8 text-xs text-muted-foreground">
                {t("VALIDATION_PANEL.NONE_YET")}
              </div>
            ) : (
              rules.map((rule, index) => (
                <RuleRow
                  key={`${rule.type}-${index}`}
                  rule={rule}
                  disabled={isPending}
                  onEdit={
                    canChange
                      ? () => {
                          setForm({ ...draftFromRule(rule), editingIndex: index });
                          setTouched(false);
                        }
                      : undefined
                  }
                  onDelete={
                    canAddOrDelete
                      ? () =>
                          void save(
                            rules.filter((_, i) => i !== index),
                            t("VALIDATION_PANEL.DELETED"),
                          )
                      : undefined
                  }
                />
              ))
            )}
          </div>

          {form ? (
            <div className="flex flex-col gap-4 rounded-sm border border-border/40 bg-card p-4">
              <p className="text-xs font-medium uppercase tracking-widest text-muted-foreground">
                {isEditing
                  ? t("VALIDATION_PANEL.EDIT_VALIDATION")
                  : t("VALIDATION_PANEL.ADD_VALIDATION")}
              </p>
              <div className="flex flex-col gap-1.5">
                <span className={LABEL_CLASS}>{t("VALIDATION_PANEL.RULE_TYPE")}</span>
                <Select
                  value={String(form.type)}
                  onValueChange={(value) =>
                    update({
                      type: Number(value) as ValidationTypeValue,
                      value: "",
                      secondaryValue: "",
                    })
                  }
                >
                  <SelectTrigger
                    className="h-9 w-full"
                    aria-label={t("VALIDATION_PANEL.RULE_TYPE")}
                  >
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {(isEditing && !typeOptions.includes(form.type)
                      ? [form.type, ...typeOptions]
                      : typeOptions
                    ).map((type) => (
                      <SelectItem key={type} value={String(type)}>
                        {ruleTypeLabel(type)}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>

              <RuleValueInputs
                key={form.editingIndex ?? "new"}
                draft={form}
                fieldType={fieldType}
                enumValues={enumValues}
                variables={variables}
                fieldName={fieldName}
                error={touched ? draftError : null}
                onChange={update}
              />

              <div className="flex flex-col gap-1.5">
                <span className={LABEL_CLASS}>{t("VALIDATION_PANEL.ERROR_MESSAGE")}</span>
                <Input
                  placeholder={t("VALIDATION_PANEL.ERROR_PLACEHOLDER")}
                  value={form.errorMessage}
                  onChange={(e) => update({ errorMessage: e.target.value })}
                />
              </div>
              <div className="flex items-center gap-2">
                <Checkbox
                  id="rule-active"
                  checked={form.isActive}
                  onCheckedChange={(checked) => update({ isActive: checked === true })}
                />
                <label
                  htmlFor="rule-active"
                  className="cursor-pointer text-xs text-muted-foreground"
                >
                  {t("VALIDATION_PANEL.ACTIVE")}
                </label>
              </div>
            </div>
          ) : (
            canAddOrDelete && (
              <Button
                type="button"
                variant="outline"
                className="w-full gap-2 border-border text-foreground hover:border-primary/40 hover:text-primary"
                onClick={() => {
                  const draft = newDraft(fieldType);
                  if (draft.type === VALIDATION_TYPE.Reference && hasOtherReference)
                    draft.type = typeOptions[0];
                  setForm(draft);
                  setTouched(false);
                }}
              >
                <Plus className="h-4 w-4" />
                {t("VALIDATION_PANEL.ADD_VALIDATION")}
              </Button>
            )
          )}
        </div>
      </ScrollArea>

      {(status || form) && (
        <div className="flex shrink-0 flex-col gap-2 border-t border-border/40 bg-card px-6 py-3">
          <StatusSnackbar status={status} />
          {form && (
            <div className="flex items-center gap-2">
              <span className="flex-1 text-xs text-muted-foreground">
                {isEditing
                  ? t("VALIDATION_PANEL.EDITING_VALIDATION")
                  : t("VALIDATION_PANEL.NEW_VALIDATION")}
              </span>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={isPending}
                onClick={() => setForm(null)}
              >
                {t("common:CANCEL")}
              </Button>
              <Button
                type="button"
                size="sm"
                disabled={isPending || Boolean(touched && draftError)}
                onClick={submit}
              >
                {submitLabel(isPending, isEditing)}
              </Button>
            </div>
          )}
        </div>
      )}
    </>
  );
}
