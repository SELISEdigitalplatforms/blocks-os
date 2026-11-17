import {
  IDataAccessRuleSet,
  IDataAccessRuleSetDto,
  IField,
  IRemoteSchemaField,
} from "@/modules/data/data-gateway/models/data-service";

const filterNonEmptyStrings = (values: (string | null | undefined)[] = []) =>
  Array.from(
    new Set(
      values
        .filter((value): value is string => typeof value === "string" && value.trim().length > 0)
        .map((value) => value.trim()),
    ),
  );

export const createEmptyAccessRuleSet = (): IDataAccessRuleSet => ({
  roles: [],
  permissions: [],
  users: [],
});

export const normalizeAccessRuleSet = (
  access?: IDataAccessRuleSetDto | null,
): IDataAccessRuleSet => ({
  roles: filterNonEmptyStrings(access?.roles ?? []),
  permissions: filterNonEmptyStrings(access?.permissions ?? []),
  users: filterNonEmptyStrings(access?.users ?? []),
});

export const normalizeSchemaFields = (fields: IRemoteSchemaField[] = []): IField[] =>
  fields.map((field) => ({
    name: field.name,
    type: field.type,
    isArray: field.isArray,
    enumValues: field.enumValues ?? [],
    isPIIData: field.isPIIData ?? false,
    isUniqueData: field.isUniqueData ?? false,
    description: field.description ?? "",
    requiredOn: field.requiredOn ?? "None",
    readAccess: normalizeAccessRuleSet(field.readAccess),
    writeAccess: normalizeAccessRuleSet(field.writeAccess),
    deleteAccess: normalizeAccessRuleSet(field.deleteAccess),
    totalRoles: field.totalRoles ?? 0,
    totalUsers: field.totalUsers ?? 0,
    totalPermissions: field.totalPermissions ?? 0,
    writeAccessLevel: field.writeAccessLevel,
    readAccessLevel: field.readAccessLevel,
    deleteAccessLevel: field.deleteAccessLevel,
    editAccessLevel: field.editAccessLevel,
    totalValidationRules: field.totalValidationRules ?? 0,
    validationRule: field.validationRule ?? null,
    defaultValue: field.defaultValue ?? null,
    fields: field.fields?.length ? normalizeSchemaFields(field.fields) : undefined,
  }));

/** Sum of totalValidationRules from field and all nested fields */
export const getTotalValidationRulesIncludingNested = (field: IField | undefined): number => {
  if (!field) return 0;
  const own = field.totalValidationRules ?? 0;
  const nested = (field.fields ?? []).reduce(
    (sum, f) => sum + getTotalValidationRulesIncludingNested(f),
    0,
  );
  return own + nested;
};

/** True if field or any nested field has active validation rules */
export const hasActiveValidationIncludingNested = (field: IField | undefined): boolean => {
  if (!field) return false;
  const ownActive = field.validationRule?.validations?.some((v) => v.isActive) ?? false;
  const nestedActive = (field.fields ?? []).some(hasActiveValidationIncludingNested);
  return ownActive || nestedActive;
};

/** Validation display info for icon (total rules, has active) */
export const getValidationDisplayInfo = (
  field: IField | undefined,
): { total: number; hasActive: boolean } => ({
  total: getTotalValidationRulesIncludingNested(field),
  hasActive: hasActiveValidationIncludingNested(field),
});

/** Build validation fieldName from ancestor path (supports arbitrary nesting depth) */
export const buildValidationFieldName = (
  ancestorPath: string[],
  fieldName: string,
): string =>
  ancestorPath.length ? `${ancestorPath.join(".")}.${fieldName}` : fieldName;

type ParentNestedField = {
  name: string;
  type?: string;
  isArray?: boolean;
  isPIIData?: boolean;
  isUniqueData?: boolean;
  requiredOn?: IField["requiredOn"];
  description?: string;
  validationRule?: unknown;
  defaultValue?: IField["defaultValue"];
  totalValidationRules?: number;
  readAccessLevel?: number;
  writeAccessLevel?: number;
  editAccessLevel?: number;
  deleteAccessLevel?: number;
  fields?: ParentNestedField[];
};

const parentToField = (p: ParentNestedField): IField => ({
  name: p.name,
  type: p.type ?? "String",
  isArray: p.isArray ?? false,
  isPIIData: p.isPIIData ?? false,
  isUniqueData: p.isUniqueData ?? false,
  requiredOn: p.requiredOn ?? "None",
  description: p.description ?? "",
  validationRule: (p.validationRule as IField["validationRule"]) ?? null,
  defaultValue: p.defaultValue ?? null,
  totalValidationRules: p.totalValidationRules ?? 0,
  readAccessLevel: p.readAccessLevel,
  writeAccessLevel: p.writeAccessLevel,
  editAccessLevel: p.editAccessLevel,
  deleteAccessLevel: p.deleteAccessLevel,
  fields: p.fields?.length ? mergeFieldsWithParentData([], p.fields) : undefined,
});

/** Merge child schema fields with parent's nested data (validation + access levels, recursive) */
export const mergeFieldsWithParentData = (
  childFields: IField[],
  parentNestedFields?: ParentNestedField[],
): IField[] => {
  if (!parentNestedFields?.length) return childFields;
  if (!childFields.length) {
    return parentNestedFields.map(parentToField);
  }
  return childFields.map((f) => {
    const parentField = parentNestedFields.find(
      (nf) => nf.name.toLowerCase() === f.name.toLowerCase(),
    );
    if (!parentField) return f;
    const mergedNested =
      parentField.fields?.length || f.fields?.length
        ? mergeFieldsWithParentData(f.fields ?? [], parentField.fields ?? [])
        : f.fields;
    return {
      ...f,
      type: parentField.type ?? f.type,
      isArray: parentField.isArray ?? f.isArray,
      isPIIData: parentField.isPIIData ?? f.isPIIData,
      isUniqueData: parentField.isUniqueData ?? f.isUniqueData,
      requiredOn: parentField.requiredOn ?? f.requiredOn,
      description: parentField.description ?? f.description,
      validationRule: (parentField.validationRule as IField["validationRule"]) ?? f.validationRule,
      // Defaults are per entity: a nested property's default is the one stored on the entity, never the child schema's.
      defaultValue: parentField.defaultValue ?? null,
      totalValidationRules: parentField.totalValidationRules ?? f.totalValidationRules,
      readAccessLevel: parentField.readAccessLevel ?? f.readAccessLevel,
      writeAccessLevel: parentField.writeAccessLevel ?? f.writeAccessLevel,
      editAccessLevel: parentField.editAccessLevel ?? f.editAccessLevel,
      deleteAccessLevel: parentField.deleteAccessLevel ?? f.deleteAccessLevel,
      fields: mergedNested,
    };
  });
};
