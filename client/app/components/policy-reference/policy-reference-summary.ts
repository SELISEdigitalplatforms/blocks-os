import { tStatic } from "@seliseblocks/genesis-os/i18n";

import {
  DEFAULT_POLICY_REFERENCE_I18N,
  LIST_OPERATORS,
  NO_VALUE_OPERATORS,
  POLICY_REFERENCE_DEFAULT_FIELD,
  REFERENCE_LOGIC,
  REFERENCE_OPERATOR,
  REFERENCE_SOURCE,
  authLabel,
  hasWhereConditions,
  operatorKeyOf,
  whereFieldNames,
  type PolicyReference,
  type PolicyReferenceGroup,
  type PolicyReferenceI18nModule,
  type PolicyReferenceRule,
} from "@/components/policy-reference/policy-reference.model";

const KEY = "POLICY_REFERENCE";

/** The operator as it reads mid-sentence ("equals", "is in"), the same words the access lines use. */
export const readableOperator = (operator: number, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N) => {
  const key = operatorKeyOf(operator);
  return key ? tStatic(module, `${KEY}.READ_${key}`) : `operator(${operator})`;
};

const splitList = (value: string | string[] | null): string[] =>
  Array.isArray(value)
    ? value
    : (value ?? "")
        .split(",")
        .map((v) => v.trim())
        .filter(Boolean);

const quote = (value: string | string[] | null, isList: boolean, module: PolicyReferenceI18nModule) => {
  if (!isList) return `“${Array.isArray(value) ? value.join(", ") : (value ?? "")}”`;
  const or = ` ${tStatic(module, `${KEY}.JOIN_OR`)} `;
  return splitList(value)
    .map((v) => `“${v}”`)
    .join(or);
};

/**
 * One WHERE condition as a sentence fragment, e.g. `UserId is the current user` or `Status equals “Active”`.
 * Like `rulePhrase` for access rules: a fixed value is quoted after the readable operator; a current-user value
 * reads "is" / "is not" for equal / not equal, so the common case says "is the current user".
 */
export function wherePhrase(rule: PolicyReferenceRule, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N): string {
  const field = rule.leftOperand;
  if (NO_VALUE_OPERATORS.includes(rule.operator)) {
    return tStatic(module, `${KEY}.PHRASE_NO_VALUE`, { field, operator: readableOperator(rule.operator, module) });
  }
  if (rule.rightSource === REFERENCE_SOURCE.AUTH) {
    const isUser = rule.rightOperand.toLowerCase() === "userid";
    const auth = authLabel(rule.rightOperand);
    if (rule.operator === REFERENCE_OPERATOR.EQUAL) {
      return isUser ? tStatic(module, `${KEY}.PHRASE_IS_CURRENT_USER`, { field }) : tStatic(module, `${KEY}.PHRASE_IS_CURRENT_USERS`, { field, auth });
    }
    if (rule.operator === REFERENCE_OPERATOR.NOT_EQUAL) {
      return isUser
        ? tStatic(module, `${KEY}.PHRASE_IS_NOT_CURRENT_USER`, { field })
        : tStatic(module, `${KEY}.PHRASE_IS_NOT_CURRENT_USERS`, { field, auth });
    }
    return tStatic(module, `${KEY}.PHRASE_CURRENT_USERS`, { field, operator: readableOperator(rule.operator, module), auth });
  }
  if (rule.rightSource === REFERENCE_SOURCE.SCHEMA_FIELD) {
    // Not allowed in a WHERE box (the editor flags it); said as stored rather than as an empty value.
    const other = rule.rightOperands?.length ? rule.rightOperands.join(", ") : rule.rightOperand;
    return tStatic(module, `${KEY}.PHRASE_RECORD_FIELD`, { field, operator: readableOperator(rule.operator, module), other });
  }
  return tStatic(module, `${KEY}.PHRASE_VALUE`, {
    field,
    operator: readableOperator(rule.operator, module),
    value: quote(rule.staticValue, LIST_OPERATORS.includes(rule.operator), module),
  });
}

/** A WHERE box as one clause: its conditions joined by the group's and / or, nested groups in brackets. */
export function summarizeWhere(group: PolicyReferenceGroup, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N): string {
  const joiner = ` ${tStatic(module, group.logicalOperator === REFERENCE_LOGIC.OR ? `${KEY}.JOIN_OR` : `${KEY}.JOIN_AND`)} `;
  const parts = [
    ...(group.rules ?? []).map((rule) => wherePhrase(rule, module)),
    ...(group.nestedGroups ?? []).filter(hasWhereConditions).map((nested) => `(${summarizeWhere(nested, module)})`),
  ];
  return parts.join(joiner);
}

/** "an" before a vowel sound, roughly: Order, Item, but a User, a Unit. */
const takesAn = (word: string) => /^[aeio]/i.test(word) || /^u(?![bcdfghjklmnpqrstvwxz][aeiouy])/i.test(word);

/**
 * A cross-schema rule as the rule list shows it (PD5), e.g.
 * `DepartmentId is an Employee DepartmentId where UserId is the current user`; for NOT_EXISTS_IN
 * `DepartmentId is not any Employee DepartmentId where …`.
 */
export function summarizePolicyReference(
  fieldName: string,
  op: "EXISTS_IN" | "NOT_EXISTS_IN",
  ref: PolicyReference,
  module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N,
): string {
  const values = { field: fieldName, schema: ref.schemaName, targetField: ref.fieldName || POLICY_REFERENCE_DEFAULT_FIELD };
  let key = "SUMMARY_NOT_EXISTS_IN";
  if (op === "EXISTS_IN") key = takesAn(ref.schemaName) ? "SUMMARY_EXISTS_IN_AN" : "SUMMARY_EXISTS_IN_A";
  const summary = tStatic(module, `${KEY}.${key}`, values);
  if (!hasWhereConditions(ref.filter)) return summary;
  return tStatic(module, `${KEY}.SUMMARY_WHERE`, { summary, where: summarizeWhere(ref.filter as PolicyReferenceGroup, module) });
}

/** The rule as a sentence under its row, e.g. `Allows Attendence rows whose EmployeeId is the ItemId of an Employee where ResourceManagerId is the current user.` */
export function policyReferenceSentence(
  policySchema: string,
  fieldName: string,
  op: "EXISTS_IN" | "NOT_EXISTS_IN",
  ref: PolicyReference,
  module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N,
): string {
  const values = { policySchema, field: fieldName, schema: ref.schemaName, targetField: ref.fieldName || POLICY_REFERENCE_DEFAULT_FIELD };
  const hasWhere = hasWhereConditions(ref.filter);
  const where = hasWhere ? summarizeWhere(ref.filter as PolicyReferenceGroup, module) : "";
  if (op === "NOT_EXISTS_IN") {
    return hasWhere
      ? tStatic(module, `${KEY}.SENTENCE_NOT_EXISTS_IN_WHERE`, { ...values, where })
      : tStatic(module, `${KEY}.SENTENCE_NOT_EXISTS_IN`, values);
  }
  if (!hasWhere) return tStatic(module, `${KEY}.SENTENCE_EXISTS_IN`, values);
  const key = takesAn(ref.schemaName) ? "SENTENCE_EXISTS_IN_WHERE_AN" : "SENTENCE_EXISTS_IN_WHERE_A";
  return tStatic(module, `${KEY}.${key}`, { ...values, where });
}

/** Equal and Not equal as the rule list's short form writes them; other operators read as words. */
const compactOperator = (operator: number, module: PolicyReferenceI18nModule) => {
  if (operator === REFERENCE_OPERATOR.EQUAL) return "=";
  if (operator === REFERENCE_OPERATOR.NOT_EQUAL) return "≠";
  return readableOperator(operator, module);
};

/** One WHERE condition in the rule list's short form, e.g. `ResourceManagerId = your UserId` or `Status = “Active”`. */
export function compactWherePhrase(rule: PolicyReferenceRule, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N): string {
  const field = rule.leftOperand;
  if (NO_VALUE_OPERATORS.includes(rule.operator)) return `${field} ${readableOperator(rule.operator, module)}`;
  if (rule.rightSource === REFERENCE_SOURCE.AUTH) {
    return `${field} ${compactOperator(rule.operator, module)} ${tStatic(module, `${KEY}.COMPACT_YOUR`, { auth: authLabel(rule.rightOperand) })}`;
  }
  if (rule.rightSource === REFERENCE_SOURCE.SCHEMA_FIELD) return wherePhrase(rule, module);
  return `${field} ${compactOperator(rule.operator, module)} ${quote(rule.staticValue, LIST_OPERATORS.includes(rule.operator), module)}`;
}

/** A WHERE box in the short form: conditions joined by and / or, nested groups in brackets. */
export function compactWhere(group: PolicyReferenceGroup, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N): string {
  const joiner = ` ${tStatic(module, group.logicalOperator === REFERENCE_LOGIC.OR ? `${KEY}.JOIN_OR` : `${KEY}.JOIN_AND`)} `;
  return [
    ...(group.rules ?? []).map((rule) => compactWherePhrase(rule, module)),
    ...(group.nestedGroups ?? []).filter(hasWhereConditions).map((nested) => `(${compactWhere(nested, module)})`),
  ].join(joiner);
}

/**
 * A cross-schema rule on one line in the rule set list, e.g.
 * `EmployeeId exists in Employee.ItemId where ResourceManagerId = your UserId`.
 */
export function compactPolicyReference(
  fieldName: string,
  op: "EXISTS_IN" | "NOT_EXISTS_IN",
  ref: PolicyReference,
  module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N,
): string {
  const values = { field: fieldName, schema: ref.schemaName, targetField: ref.fieldName || POLICY_REFERENCE_DEFAULT_FIELD };
  const summary = tStatic(module, `${KEY}.${op === "EXISTS_IN" ? "COMPACT_EXISTS_IN" : "COMPACT_NOT_EXISTS_IN"}`, values);
  if (!hasWhereConditions(ref.filter)) return summary;
  return tStatic(module, `${KEY}.SUMMARY_WHERE`, { summary, where: compactWhere(ref.filter as PolicyReferenceGroup, module) });
}

/** The fields an index on the target should cover: the WHERE fields, then the field collected. */
export const indexFields = (ref: PolicyReference): string[] => [
  ...new Set([...whereFieldNames(ref.filter), ref.fieldName || POLICY_REFERENCE_DEFAULT_FIELD]),
];

/** The always-visible note under a rule set that uses a lookup (PD4, controller ruling R11). */
export function policyReferenceNoteText(ref: PolicyReference, module: PolicyReferenceI18nModule = DEFAULT_POLICY_REFERENCE_I18N): string {
  return tStatic(module, `${KEY}.NOTE`, { target: ref.schemaName, fields: indexFields(ref).join(", ") });
}
