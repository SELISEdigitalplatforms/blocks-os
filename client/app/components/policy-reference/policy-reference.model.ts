/**
 * Shared model of a cross-schema access rule's lookup ("exists in another schema"), used by both policy editors
 * (Data Gateway and Identity and Access > Data Access). The shapes mirror each editor's own `IPolicyReference`,
 * `IPolicyRuleGroup` and `IPolicyRule`, so either editor's values pass straight in and out.
 */

/** The field a lookup collects when none is chosen: the stored id, text on every row. */
export const POLICY_REFERENCE_DEFAULT_FIELD = "ItemId";

/**
 * System entities a lookup may look into: open to rules and with a verified collection (Genesis
 * `VerifiedSystemCollections`). Any other system entity is refused on save and never matches at runtime.
 */
export const POLICY_REFERENCE_SYSTEM_TARGETS: readonly string[] = ["User", "Role"];

/** A lookup's WHERE box nests at most this many group levels, the box itself being the first. */
export const POLICY_REFERENCE_MAX_DEPTH = 3;

/** The i18n namespace a shared component reads its text from: the editor's own, which carries the same keys. */
export type PolicyReferenceI18nModule = "data.gateway.access" | "os.idp.gateway";

export const DEFAULT_POLICY_REFERENCE_I18N: PolicyReferenceI18nModule = "data.gateway.access";

/** A condition of a WHERE box, in the API's numeric shape. */
export interface PolicyReferenceRule {
  leftSource: number;
  leftOperand: string;
  operator: number;
  rightSource: number;
  rightOperand: string;
  rightOperands?: string[];
  staticValue: string | string[] | null;
  description?: string;
}

export interface PolicyReferenceGroup {
  logicalOperator: number;
  rules: PolicyReferenceRule[];
  nestedGroups: PolicyReferenceGroup[];
}

/** What an EXISTS_IN / NOT_EXISTS_IN rule looks up: values of a field of another schema, optionally filtered. */
export interface PolicyReference {
  schemaName: string;
  fieldName: string;
  filter?: PolicyReferenceGroup;
}

export interface PolicyReferenceTargetField {
  name: string;
  type: string;
  isArray: boolean;
}

/** A schema a lookup may look into, as the reference-targets API returns it. */
export interface PolicyReferenceTargetSchema {
  schemaName: string;
  description?: string;
  isSystemEntity: boolean;
  fields: PolicyReferenceTargetField[];
}

/** Numbers of the API contract (`SOURCE_TYPE_TO_NUMBER`, `OPERATOR_TO_NUMBER`, `LOGICAL_OPERATOR`). */
export const REFERENCE_SOURCE = { AUTH: 0, SCHEMA_FIELD: 1, STATIC_VALUE: 2 } as const;
export const REFERENCE_LOGIC = { AND: 0, OR: 1 } as const;
export const REFERENCE_OPERATOR = {
  EQUAL: 0,
  NOT_EQUAL: 1,
  GREATER_THAN: 2,
  GREATER_THAN_OR_EQUAL: 3,
  LESS_THAN: 4,
  LESS_THAN_OR_EQUAL: 5,
  CONTAIN: 6,
  NOT_CONTAIN: 7,
  IN: 8,
  NOT_IN: 9,
  START_WITH: 10,
  END_WITH: 11,
  IS_NULL: 12,
  IS_NOT_NULL: 13,
} as const;

export type ReferenceOperatorKey = keyof typeof REFERENCE_OPERATOR;

export const operatorKeyOf = (operator: number): ReferenceOperatorKey | undefined =>
  (Object.keys(REFERENCE_OPERATOR) as ReferenceOperatorKey[]).find((key) => REFERENCE_OPERATOR[key] === operator);

export const NO_VALUE_OPERATORS: readonly number[] = [REFERENCE_OPERATOR.IS_NULL, REFERENCE_OPERATOR.IS_NOT_NULL];
export const LIST_OPERATORS: readonly number[] = [REFERENCE_OPERATOR.IN, REFERENCE_OPERATOR.NOT_IN];
/** Operators whose right side is always typed text, never a current-user value. */
const TEXT_ONLY_OPERATORS: readonly number[] = [REFERENCE_OPERATOR.START_WITH, REFERENCE_OPERATOR.END_WITH];

/**
 * The current user's values a WHERE condition may compare with (Genesis `PolicyAuthNames`), stored the way the
 * access editor stores them. `single` values are one text each; Roles and Permissions are lists.
 */
export const POLICY_REFERENCE_AUTH_VALUES = [
  { value: "userId", label: "UserId", single: true },
  { value: "email", label: "Email", single: true },
  { value: "roles", label: "Roles", single: false },
  { value: "permissions", label: "Permissions", single: false },
  { value: "organizationId", label: "OrganizationId", single: true },
  { value: "tenantId", label: "TenantId", single: true },
] as const;

/** The Auth value's display name, matched without case as the runtime does. */
export const authLabel = (name: string): string =>
  POLICY_REFERENCE_AUTH_VALUES.find((auth) => auth.value.toLowerCase() === name.toLowerCase())?.label ?? name;

const TEXT_TYPES = ["String", "ID", "Enum"];
const NUMBER_TYPES = ["Int", "Float"];

/** Field types a value of `type` may be matched against: text with text, numbers with numbers (`ReferenceRuleCompatibility`). */
export function typeFamily(type: string): string[] {
  if (TEXT_TYPES.includes(type)) return TEXT_TYPES;
  if (NUMBER_TYPES.includes(type)) return NUMBER_TYPES;
  return [];
}

/**
 * Fields of the target a value of `sourceType` may be matched against: single values of the same kind. ItemId is a
 * text id on every row, offered first for text.
 */
export function compatibleTargetFields(
  target: { fields?: { name: string; type: string; isArray: boolean }[] } | undefined,
  sourceType: string,
): string[] {
  const family = typeFamily(sourceType);
  const names = (target?.fields ?? [])
    .filter((f) => !f.isArray && family.includes(f.type) && f.name !== POLICY_REFERENCE_DEFAULT_FIELD)
    .map((f) => f.name);
  return family === TEXT_TYPES ? [POLICY_REFERENCE_DEFAULT_FIELD, ...names] : names;
}

/** Every field of the target, ItemId first, each enabled only when it can be matched with `sourceType`. */
export function targetFieldOptions(target: PolicyReferenceTargetSchema, sourceType: string): { name: string; enabled: boolean }[] {
  const compatible = new Set(compatibleTargetFields(target, sourceType));
  const names = [POLICY_REFERENCE_DEFAULT_FIELD, ...target.fields.map((f) => f.name).filter((n) => n !== POLICY_REFERENCE_DEFAULT_FIELD)];
  return names.map((name) => ({ name, enabled: compatible.has(name) }));
}

/** The target's fields as WHERE left sides: ItemId (text) first, then its own. */
export function whereFields(target: PolicyReferenceTargetSchema): PolicyReferenceTargetField[] {
  return [
    { name: POLICY_REFERENCE_DEFAULT_FIELD, type: "ID", isArray: false },
    ...target.fields.filter((f) => f.name !== POLICY_REFERENCE_DEFAULT_FIELD),
  ];
}

/**
 * The schemas a lookup may target: the tenant's Entities and the verified system entities; on a system schema's
 * policy, the system entities only (a tenant target could be searched in the wrong database).
 */
export function allowedTargets(
  schemas: readonly PolicyReferenceTargetSchema[],
  isSystemPolicy: boolean,
): { entities: PolicyReferenceTargetSchema[]; systemEntities: PolicyReferenceTargetSchema[] } {
  return {
    entities: isSystemPolicy ? [] : schemas.filter((s) => !s.isSystemEntity),
    systemEntities: schemas.filter((s) => s.isSystemEntity && POLICY_REFERENCE_SYSTEM_TARGETS.includes(s.schemaName)),
  };
}

export type WhereFieldKind = "text" | "number" | "boolean" | "date" | "list";

export function whereFieldKind(field: PolicyReferenceTargetField | undefined): WhereFieldKind {
  if (!field) return "text";
  if (field.isArray) return "list";
  if (NUMBER_TYPES.includes(field.type)) return "number";
  if (field.type === "Boolean") return "boolean";
  if (field.type === "DateTime") return "date";
  return "text";
}

const O = REFERENCE_OPERATOR;
const COMPARE = [O.EQUAL, O.NOT_EQUAL, O.GREATER_THAN, O.GREATER_THAN_OR_EQUAL, O.LESS_THAN, O.LESS_THAN_OR_EQUAL];

/**
 * Operators a WHERE condition offers per field kind. Lookups (EXISTS_IN / NOT_EXISTS_IN) are never among them. A list
 * field compares with the current user by "includes" / "doesn't include" (Equal / Not equal: exact membership of one
 * item); Contains reads its value as a pattern, so it takes fixed values only (Genesis `PolicyLookupRuleCheck`).
 */
export const WHERE_OPERATORS: Record<WhereFieldKind, readonly number[]> = {
  text: [O.EQUAL, O.NOT_EQUAL, O.IN, O.NOT_IN, O.START_WITH, O.END_WITH, O.IS_NULL, O.IS_NOT_NULL],
  number: [...COMPARE.slice(0, 2), O.IN, O.NOT_IN, ...COMPARE.slice(2), O.IS_NULL, O.IS_NOT_NULL],
  boolean: [O.EQUAL, O.NOT_EQUAL, O.IS_NULL, O.IS_NOT_NULL],
  date: [...COMPARE, O.IS_NULL, O.IS_NOT_NULL],
  list: [O.EQUAL, O.NOT_EQUAL, O.CONTAIN, O.NOT_CONTAIN, O.IS_NULL, O.IS_NOT_NULL],
};

/** The i18n key (under `POLICY_REFERENCE.`) of a WHERE operator's label: "Includes" / "Doesn't include" on a list. */
export function whereOperatorKey(kind: WhereFieldKind, operator: number): string {
  if (kind === "list" && operator === O.EQUAL) return "OP_INCLUDES";
  if (kind === "list" && operator === O.NOT_EQUAL) return "OP_NOT_INCLUDES";
  return `OP_${operatorKeyOf(operator) ?? "EQUAL"}`;
}

/**
 * The current-user values a condition may compare with: none for numbers, dates, true/false or the text-only
 * operators (no Auth value is one of those); for a list field one text, with includes / doesn't include only; any
 * for a text field.
 */
export function authValuesFor(kind: WhereFieldKind, operator: number) {
  if (NO_VALUE_OPERATORS.includes(operator) || TEXT_ONLY_OPERATORS.includes(operator)) return [];
  if (kind === "text") return [...POLICY_REFERENCE_AUTH_VALUES];
  if (kind === "list" && (operator === O.EQUAL || operator === O.NOT_EQUAL)) {
    return POLICY_REFERENCE_AUTH_VALUES.filter((auth) => auth.single);
  }
  return [];
}

/**
 * A typed fixed value as the access editor stores it (`formRowToPolicyRule`): for In / Not in the text as typed, one
 * comma-separated string the runtime splits (`StaticList`); for any other operator the text, or null when empty.
 */
export const whereStaticValue = (operator: number, text: string): string | null =>
  LIST_OPERATORS.includes(operator) ? text : text || null;

/** A group with nothing left in it: no conditions and no groups. */
export const isEmptyGroup = (group: PolicyReferenceGroup): boolean =>
  (group.rules ?? []).length === 0 && (group.nestedGroups ?? []).length === 0;

/** A new WHERE condition on `field`: equal to a fixed value. */
export const newWhereRule = (field: string): PolicyReferenceRule => ({
  leftSource: REFERENCE_SOURCE.SCHEMA_FIELD,
  leftOperand: field,
  operator: REFERENCE_OPERATOR.EQUAL,
  rightSource: REFERENCE_SOURCE.STATIC_VALUE,
  rightOperand: "",
  rightOperands: [],
  staticValue: null,
});

export const newWhereGroup = (field: string): PolicyReferenceGroup => ({
  logicalOperator: REFERENCE_LOGIC.OR,
  rules: [newWhereRule(field)],
  nestedGroups: [],
});

/** The WHERE box's fields in order of use, each once. */
export function whereFieldNames(group: PolicyReferenceGroup | undefined): string[] {
  if (!group) return [];
  const names = [
    ...(group.rules ?? []).map((rule) => rule.leftOperand),
    ...(group.nestedGroups ?? []).flatMap(whereFieldNames),
  ].filter(Boolean);
  return [...new Set(names)];
}

/** True when the box holds at least one condition, at any depth. */
export function hasWhereConditions(group: PolicyReferenceGroup | undefined): boolean {
  if (!group) return false;
  return (group.rules ?? []).length > 0 || (group.nestedGroups ?? []).some(hasWhereConditions);
}

/** The platform's switch for cross-schema rules (Genesis `CrossSchemaAccessLevel`). */
export type PolicyReferenceAccessLevel = "Off" | "TenantSchemas" | "AllSchemas";

/**
 * Why the Another schema operators can't be picked in a rule set, or undefined when they can: never in a deny rule
 * set (allow policies only); on a tenant schema's policy from TenantSchemas; on a system schema's policy only at AllSchemas.
 */
export function policyReferenceBlock({
  level,
  isSystemPolicy,
  isDenyPolicy,
}: Readonly<{ level: PolicyReferenceAccessLevel; isSystemPolicy: boolean; isDenyPolicy: boolean }>): "deny" | "level" | undefined {
  if (isDenyPolicy) return "deny";
  if (level === "AllSchemas" || (level === "TenantSchemas" && !isSystemPolicy)) return undefined;
  return "level";
}

interface LookupRuleGroup<R> {
  rules?: R[];
  nestedGroups?: LookupRuleGroup<R>[];
}

/**
 * The lookups of a rule group at any depth (not those inside a WHERE box), one per target schema, in order. A lookup
 * whose target isn't picked yet is left out. `isLookup` tells the editor's own rule shape apart (operator key or number).
 */
export function lookupReferences<R extends { reference?: PolicyReference }>(
  group: LookupRuleGroup<R> | undefined,
  isLookup: (rule: R) => boolean,
): PolicyReference[] {
  const all = (g: LookupRuleGroup<R> | undefined): PolicyReference[] =>
    g
      ? [
          ...(g.rules ?? []).flatMap((rule) => (rule && isLookup(rule) && rule.reference?.schemaName ? [rule.reference] : [])),
          ...(g.nestedGroups ?? []).flatMap(all),
        ]
      : [];
  const seen = new Set<string>();
  return all(group).filter((ref) => !seen.has(ref.schemaName) && seen.add(ref.schemaName));
}

/** True when the rule group holds a lookup at any depth, picked target or not. */
export function hasLookupRule<R>(group: LookupRuleGroup<R> | undefined, isLookup: (rule: R) => boolean): boolean {
  if (!group) return false;
  return (group.rules ?? []).some((rule) => rule && isLookup(rule)) || (group.nestedGroups ?? []).some((g) => hasLookupRule(g, isLookup));
}
