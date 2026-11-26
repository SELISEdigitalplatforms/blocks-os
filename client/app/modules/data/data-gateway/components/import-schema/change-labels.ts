import { tStatic } from "@seliseblocks/genesis-os/i18n";
import type { ISchemaImportChange } from "@/modules/data/data-gateway/models/schema-import-export-notification";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";
const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(DATA_GATEWAY_SCHEMA_MODULE, `IMPORT_SCHEMA_MODAL.${key}`, options);

/** The review's change groups, in display order. */
export const CHANGE_GROUPS = ["fields", "policies", "validations", "indexes"] as const;
export type ChangeGroup = (typeof CHANGE_GROUPS)[number];

export const changeGroupTitle = (group: ChangeGroup): string =>
  ({
    fields: () => t("GROUP_FIELDS_AND_ACCESS"),
    policies: () => t("GROUP_ACCESS_POLICIES"),
    validations: () => t("GROUP_VALIDATION_RULES"),
    indexes: () => t("GROUP_INDEXES"),
  })[group]();

/** The group of a change address: `schema:`, `access:` and `field:` are fields and access. */
export const changeGroupOf = (field: string): ChangeGroup => {
  if (field.startsWith("policy:")) return "policies";
  if (field.startsWith("validation:")) return "validations";
  if (field.startsWith("index:")) return "indexes";
  return "fields";
};

/** The changes of a row by group; a group without changes is left out. */
export const groupChanges = (changes: ISchemaImportChange[]) =>
  CHANGE_GROUPS.map((group) => ({
    group,
    changes: changes.filter((c) => changeGroupOf(c.field) === group),
  })).filter((entry) => entry.changes.length > 0);

// Property names as the server writes them in `field:<name>.<property>` and `validation:<field>:<Rule>.<property>`.
export const FIELD_PROPERTY_KEYS: Record<string, string> = {
  type: "PROPERTY_TYPE",
  isArray: "PROPERTY_IS_ARRAY",
  enumValues: "PROPERTY_ENUM_VALUES",
  isPIIData: "PROPERTY_IS_PII_DATA",
  isUniqueData: "PROPERTY_IS_UNIQUE_DATA",
  description: "PROPERTY_DESCRIPTION",
  isReferenceField: "PROPERTY_IS_REFERENCE_FIELD",
  referenceFieldType: "PROPERTY_REFERENCE_FIELD_TYPE",
  readAccessLevel: "PROPERTY_READ_ACCESS",
  writeAccessLevel: "PROPERTY_WRITE_ACCESS",
  editAccessLevel: "PROPERTY_EDIT_ACCESS",
  deleteAccessLevel: "PROPERTY_DELETE_ACCESS",
  defaultValue: "PROPERTY_DEFAULT_VALUE",
  requiredOn: "PROPERTY_REQUIRED_ON",
};

export const RULE_PROPERTY_KEYS: Record<string, string> = {
  value: "PROPERTY_VALUE",
  secondaryValue: "PROPERTY_SECONDARY_VALUE",
  errorMessage: "PROPERTY_ERROR_MESSAGE",
  isActive: "PROPERTY_IS_ACTIVE",
  evaluationVersion: "PROPERTY_EVALUATION_VERSION",
  when: "PROPERTY_WHEN",
  targetFilter: "PROPERTY_TARGET_FILTER",
};

// The properties of a policy and an index value (`policy:` and `index:` changes), in the order the review lists them.
export const POLICY_PROPERTY_KEYS: Record<string, string> = {
  isAllowPolicy: "PROPERTY_IS_ALLOW_POLICY",
  policyDescription: "PROPERTY_DESCRIPTION",
  priority: "PROPERTY_PRIORITY",
  ruleGroup: "PROPERTY_RULE_GROUP",
  fieldNames: "PROPERTY_FIELD_NAMES",
};

export const INDEX_PROPERTY_KEYS: Record<string, string> = {
  fields: "PROPERTY_INDEX_FIELDS",
  isUnique: "PROPERTY_IS_UNIQUE_DATA",
};

const SCHEMA_PROPERTY_KEYS: Record<string, string> = {
  description: "PROPERTY_DESCRIPTION",
  schemaType: "PROPERTY_SCHEMA_TYPE",
};

const ACCESS_KEYS: Record<string, string> = {
  read: "PROPERTY_READ_ACCESS",
  write: "PROPERTY_WRITE_ACCESS",
  edit: "PROPERTY_EDIT_ACCESS",
  delete: "PROPERTY_DELETE_ACCESS",
};

const POLICY_TYPE_KEYS: Record<string, string> = {
  rls: "POLICY_ROW_LEVEL",
  cls: "POLICY_COLUMN_LEVEL",
};

/** Splits `<name>.<property>` on the last dot when the property is a known one, so dotted names stay whole. */
const splitProperty = (rest: string, known: Record<string, string>): [string, string | null] => {
  const dot = rest.lastIndexOf(".");
  if (dot > 0 && known[rest.slice(dot + 1)])
    return [rest.slice(0, dot), known[rest.slice(dot + 1)]];
  return [rest, null];
};

const fieldLabel = (rest: string) => {
  const [name, property] = splitProperty(rest, FIELD_PROPERTY_KEYS);
  return property
    ? t("LABEL_FIELD_PROPERTY", { name, property: t(property) })
    : t("LABEL_FIELD", { name });
};

// policy:<rls|cls>:<name>:<OPERATION>; the name may itself hold colons.
const policyLabel = (rest: string) => {
  const parts = rest.split(":");
  if (parts.length < 3 || !POLICY_TYPE_KEYS[parts[0]]) return null;
  return t("LABEL_POLICY", {
    type: t(POLICY_TYPE_KEYS[parts[0]]),
    name: parts.slice(1, -1).join(":"),
    operation: parts.at(-1) ?? "",
  });
};

// validation:<field>:<RuleType>[.<property>]; the field may itself hold colons.
const validationLabel = (rest: string) => {
  const colon = rest.lastIndexOf(":");
  if (colon <= 0) return null;
  const [rule, property] = splitProperty(rest.slice(colon + 1), RULE_PROPERTY_KEYS);
  const label = t("LABEL_RULE", { rule, field: rest.slice(0, colon) });
  return property ? t("LABEL_WITH_PROPERTY", { label, property: t(property) }) : label;
};

/**
 * The console's label of a change, built from its address with English keys. An address this console
 * does not know (a newer server) falls back to the server's own label, then to the address itself.
 */
export const changeLabel = (change: Pick<ISchemaImportChange, "field" | "label">): string => {
  const colon = change.field.indexOf(":");
  const prefix = colon === -1 ? "" : change.field.slice(0, colon);
  const rest = change.field.slice(colon + 1);
  let label: string | null = null;
  if (prefix === "field" && rest) label = fieldLabel(rest);
  else if (prefix === "schema" && SCHEMA_PROPERTY_KEYS[rest]) label = t(SCHEMA_PROPERTY_KEYS[rest]);
  else if (prefix === "access" && ACCESS_KEYS[rest])
    label = t("LABEL_SCHEMA_ACCESS", { property: t(ACCESS_KEYS[rest]) });
  else if (prefix === "policy") label = policyLabel(rest);
  else if (prefix === "validation") label = validationLabel(rest);
  else if (prefix === "index" && rest) label = t("LABEL_INDEX", { name: rest });
  return label ?? (change.label || change.field);
};
