import { useState } from "react";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Input } from "@/components/ui-kits/input/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { TableCell, TableRow } from "@/components/ui-kits/table/table";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import {
  Check,
  ChevronDown,
  Copy,
  MoreVertical,
  Shield,
  Trash,
} from "lucide-react";
import {
  FieldErrors,
  UseFormRegister,
  UseFormSetValue,
  UseFormWatch,
  FieldArrayWithId,
} from "react-hook-form";
import { FieldAccessTarget } from "@/modules/data/data-gateway/models/schema-access.types";
import { IField, IDataAccessRuleSet, IFieldDefaultValue, IFieldValidationRule, ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { PropertyRow } from "@/modules/data/data-gateway/models/schema-structure.types";
import { PropertyTypeSelector } from "@/modules/data/data-gateway/components/schema-structure/property-type-selector";
import { EnumValuesEditor } from "@/modules/data/data-gateway/components/schema-structure/enum-values-editor";
import { useReadonlyExpanded } from "@/modules/data/data-gateway/hooks/use-readonly-expanded";
import {
  readonlyPropertyNames,
  typeOptions,
} from "@/modules/data/data-gateway/constants/input-restrictions";
import { allowLettersNumbersUnderscoreKeyDown, SCHEMA_NAME_ALLOWED_PATTERN } from "@/modules/data/data-gateway/utils/input-restriction.util";
import {
  ACCESS_LEVEL_TO_TYPE,
  ACCESS_TYPE_SHORT_LABELS,
  ACCESS_TYPES,
} from "@/modules/data/data-gateway/constants/schema-access-control";
import { getValidationDisplayInfo } from "@/modules/data/data-gateway/utils/schema-normalization";
import { findChildSchemaByType } from "@/modules/data/data-gateway/utils/schema-structure.utils";
import { PROPERTY_FIELD_CLASS } from "@/modules/data/data-gateway/components/schema-structure/property-field-styles";
import { FieldFlags, FlagToggleChip, RequiredBadge, TypeChip, flagTitlesFromField, flagsFromField } from "@/modules/data/data-gateway/components/primitives";
import { DefaultValueButton } from "@/modules/data/data-gateway/components/schema-structure/default-value-button";
import { FieldCount, TreeStem, TreeToggle } from "@/modules/data/data-gateway/components/schema-structure/property-tree";
import { useT, tStatic, type TFunction } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

/**
 * The three genuine booleans on a property, as one column.
 *
 * They used to be three columns of switches that stayed on screen in view mode
 * looking like controls you could touch, each with a tooltip explaining why you
 * could not. The aria-labels are unchanged so the edit-mode contract holds.
 */
const FLAG_SWITCHES = [
  { key: "isArray", label: "ARR", get title() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DESKTOP_ROW.ISARRAY"); }, notForChildTypes: false },
  { key: "isPIIData", label: "PII", get title() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DESKTOP_ROW.ISPII"); }, notForChildTypes: true },
  { key: "isUniqueData", label: "UQ", get title() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DESKTOP_ROW.ISUNIQUE"); }, notForChildTypes: true },
] as const;

interface SchemaDesktopRowProps {
  field: FieldArrayWithId<{ properties: IField[] }, "properties", "id">;
  index: number;
  isEditMode: boolean;
  isReadOnly: boolean;
  isNewField: boolean;
  selectedRows: Record<string, boolean>;
  onRowSelect: (fieldId: string, selected: boolean) => void;
  register: UseFormRegister<{ properties: IField[] }>;
  watch: UseFormWatch<{ properties: IField[] }>;
  setValue: UseFormSetValue<{ properties: IField[] }>;
  errors: FieldErrors<{ properties: IField[] }>;
  properties: PropertyRow[];
  onDuplicate: (index: number) => void;
  onDelete: (index: number) => void;
  schemaId: string;
  schemaName: string;
  schemaType: number;
  schemaReadAccess?: IDataAccessRuleSet;
  schemaWriteAccess?: IDataAccessRuleSet;
  schemaDeleteAccess?: IDataAccessRuleSet;
  openTypePopoverIndex: number | null;
  setOpenTypePopoverIndex: (index: number | null) => void;
  schemaItems: ISchemaDetails[];
  onTypeSearchChange: (value: string) => void;
  searchText: string;
  onOpenAccessDrawer: (fieldTarget: FieldAccessTarget | undefined, title: string) => void;
  onOpenValidationDrawer: (fieldName: string, validationRule?: IFieldValidationRule | null) => void;
  /** Opens the field's default value; the button shows only when this is given and `showDefaultButton` is on. */
  onOpenDefaultDrawer?: (fieldName: string, defaultValue?: IFieldDefaultValue | null) => void;
  /** Defaults apply on insert, so only entities (and properties nested in them) get the button. */
  showDefaultButton?: boolean;
  /** The Rules-column panel open for this row in the docked inspector, if any. */
  activeRule?: "validation" | "default" | null;
  isExpanded?: boolean;
  onToggleExpand?: (index: number) => void;
  /** Why this object property can't be opened (its type contains itself); null when it can. */
  expandBlockedReason?: string | null;
  childSchema?: ISchemaDetails | null;
  totalFieldsLength: number;
  /** Show Access column (false only when Child schema viewed directly in Child tab) */
  showAccessColumn?: boolean;
  /** Show Access | Validation column (false in Child tab = 3-column layout) */
  showAccessValidationColumn?: boolean;
  /** Total visible desktop columns including optional checkbox/access columns */
  visibleColumnCount: number;
  /** Original field from schema API (fallback for nested validation count when form strips it) */
  originalFieldFromSchema?: IField | null;
}

/** The row's state-dependent texts, so the row markup only places them. */
const desktopRowLabels = (
  t: TFunction,
  row: {
    fieldName: string;
    schemaName: string;
    childSchemaName: string;
    isExpanded: boolean;
    isNewField: boolean;
    isReadOnly: boolean;
    validationTotal: number;
  },
) => ({
  drawerTitle: row.fieldName
    ? t("SCHEMA_DESKTOP_ROW.ACCESS_FOR_FIELDNAME", { fieldName: row.fieldName })
    : t("SCHEMA_DESKTOP_ROW.ACCESS_FOR_SCHEMANAME", { schemaName: row.schemaName }),
  toggleLabel: row.isExpanded
    ? t("SCHEMA_DESKTOP_ROW.COLLAPSE_SCHEMANAME", { schemaName: row.childSchemaName })
    : t("SCHEMA_DESKTOP_ROW.EXPAND_SCHEMANAME_ATTRIBUTES", { schemaName: row.childSchemaName }),
  descriptionPlaceholder: row.isReadOnly ? "—" : t("SCHEMA_DESKTOP_ROW.ADD_DESCRIPTION"),
  accessUnavailable: row.isNewField
    ? t("SCHEMA_DESKTOP_ROW.SAVE_THE_FIELD_BEFORE_SETTING_ACCESS")
    : t("SCHEMA_DESKTOP_ROW.ACCESS_IS_NOT_AVAILABLE_FOR_CUSTOM"),
  validationUnavailable: row.isNewField
    ? t("SCHEMA_DESKTOP_ROW.SAVE_THE_FIELD_BEFORE_ADDING")
    : t("SCHEMA_DESKTOP_ROW.VALIDATIONS_ARE_ONLY_AVAILABLE_FOR"),
  manageValidations:
    row.validationTotal > 0
      ? t("SCHEMA_DESKTOP_ROW.MANAGE_VALIDATIONS_FOR_TOTAL", { name: row.fieldName, total: row.validationTotal })
      : t("SCHEMA_DESKTOP_ROW.MANAGE_VALIDATIONS_FOR", { name: row.fieldName }),
});

export function SchemaDesktopRow({
  field,
  index,
  isEditMode,
  isReadOnly,
  isNewField,
  selectedRows,
  onRowSelect,
  register,
  watch,
  setValue,
  errors,
  properties,
  onDuplicate,
  onDelete,
  schemaId: _schemaId,
  schemaName,
  schemaReadAccess: _schemaReadAccess,
  schemaWriteAccess: _schemaWriteAccess,
  schemaDeleteAccess: _schemaDeleteAccess,
  openTypePopoverIndex,
  setOpenTypePopoverIndex,
  schemaItems,
  onTypeSearchChange,
  searchText,
  onOpenAccessDrawer,
  onOpenValidationDrawer,
  onOpenDefaultDrawer,
  activeRule = null,
  showDefaultButton = false,
  isExpanded,
  onToggleExpand,
  expandBlockedReason = null,
  childSchema,
  schemaType,
  totalFieldsLength,
  showAccessColumn = true,
  showAccessValidationColumn = true,
  visibleColumnCount,
  originalFieldFromSchema,
}: Readonly<SchemaDesktopRowProps>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [focusEnumEditor, setFocusEnumEditor] = useState(false);
  const compactCellClass = "py-3 align-middle";
  const [isReadonlyExpanded, setIsReadonlyExpanded] = useReadonlyExpanded();
  const name = watch(`properties.${index}.name`);
  const propertyValue = (properties?.[index] ?? null) as IField | null;
  const fieldSource = (propertyValue ?? (field as unknown as IField)) || undefined;
  const fieldName = (fieldSource?.name || name || "").trim();
  const fieldForValidation = fieldSource?.fields?.length
    ? fieldSource
    : (originalFieldFromSchema ?? fieldSource);
  const validationInfo = getValidationDisplayInfo(fieldForValidation);
  const defaultValue = fieldForValidation?.defaultValue ?? null;

  const fieldTarget: FieldAccessTarget | undefined = fieldName
    ? {
        name: fieldName,
        readAccess: fieldSource?.readAccess,
        writeAccess: fieldSource?.writeAccess,
        deleteAccess: fieldSource?.deleteAccess,
      }
    : undefined;


  const hasNonInheritedPolicy = [
    fieldSource?.readAccessLevel,
    fieldSource?.writeAccessLevel,
    fieldSource?.editAccessLevel,
  ].some(
    (level) =>
      (ACCESS_LEVEL_TO_TYPE[level ?? 0] ?? ACCESS_TYPES.INHERITED) !== ACCESS_TYPES.INHERITED,
  );

  const currentType = watch(`properties.${index}.type`);
  const description = watch(`properties.${index}.description`) ?? "";
  const isPrimitiveType = typeOptions.includes(currentType);
  // A list of objects can be counted (At least / At most items); a single object takes no rule.
  const canValidate = isPrimitiveType || Boolean(watch(`properties.${index}.isArray`));
  const resolvedChildSchema = childSchema ?? findChildSchemaByType(schemaItems, currentType);
  const isChildType = Boolean(resolvedChildSchema);
  const labels = desktopRowLabels(t, {
    fieldName,
    schemaName,
    childSchemaName: resolvedChildSchema?.schemaName ?? "",
    isExpanded: Boolean(isExpanded),
    isNewField,
    isReadOnly,
    validationTotal: validationInfo.total,
  });
  const { drawerTitle } = labels;

  // For entity type schemas, show section headers and handle collapse
  const isEntityType = schemaType === 1;
  const readonlyFieldsCount = isEntityType
    ? properties.filter((p) => readonlyPropertyNames.includes(p.name)).length
    : 0;
  const isFirstRow = isEntityType && index === 0;
  const isRowVisible =
    (!isEntityType || !isReadOnly || isReadonlyExpanded) && (totalFieldsLength > 0 || isEditMode);
  const modeLabels = {
    None: t("SCHEMA_DESKTOP_ROW.NONE"),
    Insert: t("SCHEMA_DESKTOP_ROW.INSERT"),
    Update: t("common:UPDATE"),
    Both: t("SCHEMA_DESKTOP_ROW.BOTH"),
  };

  return (
    <>
      {/* Readonly Properties Section Header - Always show at index 0 for entity types */}
      {isFirstRow && (
        <TableRow className="hover:bg-transparent">
          <TableCell colSpan={visibleColumnCount} className="bg-primary/5 px-4 py-2">
            <button
              type="button"
              onClick={() => setIsReadonlyExpanded(!isReadonlyExpanded)}
              className="flex w-full items-center gap-2 text-sm font-medium text-foreground transition-colors hover:text-primary"
            >
              <ChevronDown
                className={cn(
                  "h-4 w-4 transition-transform duration-200",
                  isReadonlyExpanded ? "rotate-0" : "-rotate-90",
                )}
              />
              <span>{t("SCHEMA_DESKTOP_ROW.DEFAULT_PROPERTIES_READONLYFIELDSCOUNT", { readonlyFieldsCount })}</span>
            </button>
          </TableCell>
        </TableRow>
      )}
      {/* Only render the row if not collapsed OR if not readonly */}
      {isRowVisible && (
        <TableRow
          key={field.name}
          className={cn(isReadOnly && isEntityType && "bg-primary/5 hover:bg-primary/10", activeRule && "bg-primary/[0.06]")}
        >
          {isEditMode && (
            <TableCell className={compactCellClass}>
              <Tooltip>
                <TooltipTrigger asChild>
                  <div>
                    <Checkbox
                      checked={!!selectedRows[field.id]}
                      onCheckedChange={(value) => onRowSelect(field.id, value === true)}
                      disabled={isNewField}
                      aria-label={t("SCHEMA_DESKTOP_ROW.SELECT_NAME", { name: name || t("SCHEMA_DESKTOP_ROW.PROPERTY") })}
                    />
                  </div>
                </TooltipTrigger>
                {isNewField && <TooltipContent>{t("SCHEMA_DESKTOP_ROW.SAVE_THE_FIELD_BEFORE_SELECTING")}</TooltipContent>}
              </Tooltip>
            </TableCell>
          )}

          {/* Property: in view mode, the tree's chevron slot, the name, and an object's field count */}
          <TableCell className={cn(compactCellClass, "relative")}>
            {!isEditMode ? (
              <>
                {isExpanded && <TreeStem depth={0} />}
                <div className="flex min-w-0 items-center gap-1.5">
                  <span className="flex w-5 shrink-0 items-center justify-center">
                    {isChildType && resolvedChildSchema && onToggleExpand && (
                      <TreeToggle
                        expanded={Boolean(isExpanded)}
                        label={labels.toggleLabel}
                        blockedReason={expandBlockedReason}
                        onToggle={() => onToggleExpand(index)}
                      />
                    )}
                  </span>
                  <span className="truncate pl-0.5 font-mono text-[13px] text-foreground" title={name}>
                    {name}
                  </span>
                  {isChildType && <FieldCount count={resolvedChildSchema?.fields?.length} />}
                </div>
              </>
            ) : (
            <div className="flex h-9 flex-col justify-center gap-0.5">
              <Input
                {...register(`properties.${index}.name`, {
                  required: t("SCHEMA_DESKTOP_ROW.PROPERTY_NAME_IS_REQUIRED"),
                  pattern: {
                    value: SCHEMA_NAME_ALLOWED_PATTERN,
                    message:
                      t("SCHEMA_DESKTOP_ROW.ONLY_LETTERS_NUMBERS_AND_ARE_ALLOWED"),
                  },
                  validate: (value) => {
                    const allNames = properties.map((p) => p.name.trim().toLowerCase());
                    const occurrences = allNames.filter(
                      (n) => n === value.trim().toLowerCase(),
                    ).length;
                    return occurrences <= 1 || t("SCHEMA_DESKTOP_ROW.DUPLICATE_PROPERTY_NAME_NOT_ALLOWED");
                  },
                })}
                placeholder={t("SCHEMA_DESKTOP_ROW.CLICK_TO_EDIT")}
                readOnly={!isEditMode || isReadOnly}
                onChange={(e) => {
                  const filtered = e.target.value
                    .replace(/[^A-Za-z0-9_]/g, "")
                    .replace(/^[0-9]+/, "");
                  setValue(`properties.${index}.name`, filtered, {
                    shouldValidate: true,
                    shouldDirty: true,
                  });
                }}
                onPaste={(e) => {
                  const pasted = e.clipboardData.getData("text");
                  const filtered = pasted
                    .replace(/[^A-Za-z0-9_]/g, "")
                    .replace(/^[0-9]+/, "");
                  if (filtered !== pasted) {
                    e.preventDefault();
                    const target = e.target as HTMLInputElement;
                    const newValue =
                      target.value.slice(0, target.selectionStart ?? target.value.length) +
                      filtered +
                      target.value.slice(target.selectionEnd ?? target.value.length);
                    setValue(`properties.${index}.name`, newValue, {
                      shouldValidate: true,
                      shouldDirty: true,
                    });
                  }
                }}
                onKeyDown={allowLettersNumbersUnderscoreKeyDown}
                className={cn(
                  PROPERTY_FIELD_CLASS,
                  isEditMode && isReadOnly ? "cursor-not-allowed bg-muted opacity-50" : "",
                  errors.properties?.[index]?.name ? "border-red-500" : "",
                )}
              />
              {errors.properties?.[index]?.name?.message && (
                <p className="text-xs leading-4 text-red-500">
                  {errors.properties?.[index]?.name?.message}
                </p>
              )}
            </div>
            )}
          </TableCell>

          {/* Property Type */}
          <TableCell className={compactCellClass}>
            <div className="flex h-9 flex-col justify-center">
              <div className="flex min-w-0 items-center gap-1.5">
                {!isEditMode ? (
                  <TypeChip
                    type={currentType}
                    isArray={watch(`properties.${index}.isArray`)}
                    className="min-w-0 max-w-full truncate"
                  />
                ) : (
                <div className="min-w-0 flex-1">
                  <PropertyTypeSelector
                    index={index}
                    value={watch(`properties.${index}.type`)}
                    isOpen={openTypePopoverIndex === index}
                    onOpenChange={(open) => {
                      if (!open) {
                        setOpenTypePopoverIndex(null);
                      } else if (isEditMode && !isReadOnly) {
                        setOpenTypePopoverIndex(index);
                      }
                    }}
                    onSelect={(type) => {
                      setValue(`properties.${index}.type`, type, { shouldDirty: true });
                      setFocusEnumEditor(type === "Enum" && currentType !== "Enum");
                      if (type === "Enum") {
                        setValue(`properties.${index}.enumValues`, watch(`properties.${index}.enumValues`) ?? [], {
                          shouldDirty: true,
                        });
                      } else {
                        setValue(`properties.${index}.enumValues`, [], { shouldDirty: true });
                      }
                      setOpenTypePopoverIndex(null);
                    }}
                    isReadOnly={isReadOnly}
                    isEditMode={isEditMode}
                    schemaItems={schemaItems}
                    onSearchChange={onTypeSearchChange}
                    searchText={searchText}
                    isChildType={isChildType}
                  />
                </div>
                )}
              </div>
            </div>
            {currentType === "Enum" && (
              <EnumValuesEditor
                values={watch(`properties.${index}.enumValues`) ?? []}
                onChange={(vals) =>
                  setValue(`properties.${index}.enumValues`, vals, { shouldDirty: true })
                }
                disabled={!isEditMode || isReadOnly}
              autoFocus={focusEnumEditor}
              onAutoFocused={() => setFocusEnumEditor(false)}
              />
            )}
          </TableCell>

          {/* Required */}
          <TableCell className={compactCellClass}>
              {!isEditMode ? (
                isPrimitiveType ? (
                  <RequiredBadge requiredOn={watch(`properties.${index}.requiredOn`)} />
                ) : null
              ) : isPrimitiveType && <Select
                value={watch(`properties.${index}.requiredOn`) ?? "None"}
                onValueChange={(value) => setValue(`properties.${index}.requiredOn`, value as IField["requiredOn"], { shouldDirty: true })}
                disabled={!isEditMode || isReadOnly}
              >
                <SelectTrigger
                  aria-label={t("SCHEMA_DESKTOP_ROW.ISREQUIRED_FOR_NAME", { name: name || t("SCHEMA_DESKTOP_ROW.PROPERTY") })}
                  className={cn("h-9", PROPERTY_FIELD_CLASS)}
                >
                  <SelectValue />
                </SelectTrigger>
                {/* As wide as the field it opens from; the shared 8rem floor would win otherwise. */}
                <SelectContent className="w-(--radix-select-trigger-width) min-w-0">
                  {(["None", "Insert", "Update", "Both"] as const).map((mode) => (
                    <SelectItem key={mode} value={mode} className="py-1 pl-7 text-[13px]">
                      {modeLabels[mode]}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>}
          </TableCell>

          {/* Flags */}
          <TableCell className={compactCellClass}>
            {!isEditMode ? (
              // Every board shows ARR as its own chip even when the type chip
              // already carries a name (Address, OrderItem) — the type name
              // alone doesn't say "array" for non-primitive types, so this
              // can't be dropped as redundant.
              <FieldFlags
                flags={flagsFromField({
                  isArray: watch(`properties.${index}.isArray`),
                  isPIIData: watch(`properties.${index}.isPIIData`),
                  isUniqueData: watch(`properties.${index}.isUniqueData`),
                  defaultValue,
                })}
                titles={flagTitlesFromField({ defaultValue })}
              />
            ) : (
              <div className="flex h-9 items-center gap-1.5">
                {FLAG_SWITCHES.map(({ key, label, title, notForChildTypes }) => {
                  const disabled = isReadOnly || (notForChildTypes && isChildType);
                  const chip = (
                    <FlagToggleChip
                      flag={label}
                      active={watch(`properties.${index}.${key}`) === true}
                      disabled={disabled}
                      onToggle={() =>
                        setValue(
                          `properties.${index}.${key}`,
                          watch(`properties.${index}.${key}`) !== true,
                          { shouldDirty: true },
                        )
                      }
                    />
                  );
                  if (!disabled) return <span key={key}>{chip}</span>;
                  return (
                    <Tooltip key={key}>
                      <TooltipTrigger asChild>{chip}</TooltipTrigger>
                      <TooltipContent>
                        {notForChildTypes && isChildType
                          ? t("SCHEMA_DESKTOP_ROW.TITLE_IS_NOT_APPLICABLE_FOR_CHILD", { title })
                          : t("SCHEMA_DESKTOP_ROW.TITLE_IS_READ_ONLY_FOR_DEFAULT", { title })}
                      </TooltipContent>
                    </Tooltip>
                  );
                })}
              </div>
            )}
          </TableCell>

          {/* Description */}
          <TableCell className={cn(compactCellClass, !isEditMode && "px-3 md:px-3")}>
            {!isEditMode ? (
              <span
                className={cn(
                  "block truncate text-xs",
                  description ? "text-muted-foreground" : "text-muted-foreground/40",
                )}
                title={description || undefined}
              >
                {description || "—"}
              </span>
            ) : (
              <div className="flex h-9 min-w-0 flex-col justify-center">
                <Input
                  value={description}
                  onChange={(e) =>
                    setValue(`properties.${index}.description`, e.target.value, {
                      shouldDirty: true,
                    })
                  }
                  placeholder={labels.descriptionPlaceholder}
                  readOnly={isReadOnly}
                  className={cn(
                    "min-w-0",
                    PROPERTY_FIELD_CLASS,
                    isReadOnly && "cursor-not-allowed bg-muted opacity-50",
                  )}
                />
              </div>
            )}
          </TableCell>

          {/* Rules (hidden in Child tab, and in edit mode where it does nothing) —
              same bordered-chip language as the CRUD cells in the Security
              table: a neutral outline until something is actually set, then
              a tier-tinted fill (custom-access teal, validation-rule blue). */}
          {!isEditMode && showAccessValidationColumn && (
            <TableCell className={compactCellClass}>
              <div className="flex h-9 items-center gap-1">
                {showAccessColumn && (
                  isNewField || !isPrimitiveType ? (
                    <Tooltip>
                      <TooltipTrigger asChild>
                        <button
                          type="button"
                          disabled
                          className="flex h-[26px] w-[26px] shrink-0 cursor-not-allowed items-center justify-center rounded-md border border-border/60 text-muted-foreground/50"
                          aria-label={labels.accessUnavailable}
                        >
                          <Shield className="h-3.5 w-3.5" />
                        </button>
                      </TooltipTrigger>
                      <TooltipContent>
                        {labels.accessUnavailable}
                      </TooltipContent>
                    </Tooltip>
                  ) : (
                    <Tooltip>
                      <TooltipTrigger asChild>
                        <button
                          type="button"
                          onClick={() => onOpenAccessDrawer(fieldTarget, drawerTitle)}
                          className={cn(
                            "flex h-[26px] w-[26px] shrink-0 items-center justify-center rounded-md border transition-colors focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                            hasNonInheritedPolicy
                              ? "border-access-custom-border bg-access-custom-bg text-access-custom-fg"
                              : "border-border text-muted-foreground hover:border-primary/40 hover:text-primary",
                          )}
                          aria-label={t("SCHEMA_DESKTOP_ROW.VIEW_ACCESS_FOR_NAME", { name: fieldTarget?.name || schemaName })}
                        >
                          <Shield className="h-3.5 w-3.5" />
                        </button>
                      </TooltipTrigger>
                      <TooltipContent>
                        <div className="flex items-center gap-1.5 text-xs">
                          {(
                            [
                              { label: t("common:VIEW"), level: fieldSource?.readAccessLevel },
                              { label: t("common:CREATE"), level: fieldSource?.writeAccessLevel },
                              { label: t("common:EDIT"), level: fieldSource?.editAccessLevel },
                            ] as const
                          ).map(({ label, level }, i) => (
                            <span key={label} className="flex items-center gap-1.5">
                              {i > 0 && <span className="text-muted-foreground">|</span>}
                              <span className="text-muted-foreground">{label}:</span>
                              <span>
                                {
                                  ACCESS_TYPE_SHORT_LABELS[
                                    ACCESS_LEVEL_TO_TYPE[level ?? 0] ?? ACCESS_TYPES.INHERITED
                                  ]
                                }
                              </span>
                            </span>
                          ))}
                        </div>
                      </TooltipContent>
                    </Tooltip>
                  )
                )}

                {isNewField || !canValidate ? (
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <button
                        type="button"
                        disabled
                        className="flex h-[26px] min-w-[28px] shrink-0 cursor-not-allowed items-center justify-center gap-1 rounded-md border border-border/60 px-1 text-muted-foreground/50"
                        aria-label={labels.validationUnavailable}
                      >
                        <Check className="h-3.5 w-3.5" strokeWidth={2.5} />
                      </button>
                    </TooltipTrigger>
                    <TooltipContent>
                      {labels.validationUnavailable}
                    </TooltipContent>
                  </Tooltip>
                ) : (
                  <button
                    type="button"
                    onClick={() =>
                      onOpenValidationDrawer(fieldName, fieldForValidation?.validationRule)
                    }
                    aria-expanded={activeRule === "validation"}
                    className={cn(
                      "flex h-[26px] min-w-[28px] shrink-0 items-center justify-center gap-1 rounded-md border px-1 transition-colors focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                      activeRule === "validation"
                        ? "border-primary bg-primary/15 text-primary"
                        : validationInfo.total > 0
                          ? "border-primary/30 bg-primary/10 text-primary"
                          : "border-border text-muted-foreground hover:border-primary/40 hover:text-primary",
                    )}
                    aria-label={labels.manageValidations}
                  >
                    <Check className="h-3.5 w-3.5" strokeWidth={2.5} />
                    {validationInfo.total > 0 && (
                      <span aria-hidden className="text-[11px] font-semibold">
                        {validationInfo.total}
                      </span>
                    )}
                  </button>
                )}

                {showDefaultButton && onOpenDefaultDrawer && (
                  <DefaultValueButton
                    fieldName={fieldName}
                    fieldType={currentType}
                    isNewField={isNewField}
                    defaultValue={defaultValue}
                    active={activeRule === "default"}
                    onOpen={() => onOpenDefaultDrawer(fieldName, defaultValue)}
                  />
                )}
              </div>
            </TableCell>
          )}

          {/* Actions */}
          {isEditMode && (
          <TableCell className="py-1 text-right align-middle md:py-1.5">
            {!isReadOnly && (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    variant="ghost"
                    className="h-5 w-5 p-0"
                    aria-label={t("SCHEMA_DESKTOP_ROW.MORE_ACTIONS_FOR_NAME", { name: name || t("SCHEMA_DESKTOP_ROW.PROPERTY") })}
                  >
                    <MoreVertical className="h-4 w-4" />
                  </Button>
                </DropdownMenuTrigger>

                <DropdownMenuContent align="end">
                  <DropdownMenuItem className="cursor-pointer" onClick={() => onDuplicate(index)}>
                    <Copy className="mr-2 h-4 w-4" />
                    <span>{t("SCHEMA_DESKTOP_ROW.DUPLICATE")}</span>
                  </DropdownMenuItem>

                  <DropdownMenuItem className="cursor-pointer" onClick={() => onDelete(index)}>
                    <Trash className="mr-2 h-4 w-4 text-red-500" />
                    <span className="text-red-500">{t("common:DELETE")}</span>
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
          </TableCell>
          )}
        </TableRow>
      )}
    </>
  );
}
