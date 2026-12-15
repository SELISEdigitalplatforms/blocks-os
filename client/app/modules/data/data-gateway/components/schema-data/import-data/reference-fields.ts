import type { IField } from "@/modules/data/data-gateway/models/data-service";
import { VALIDATION_TYPE } from "@/modules/data/data-gateway/utils/validation-rules.util";

const hasReferenceRule = (field: IField): boolean =>
  !!field.validationRule &&
  !field.validationRule.isDeleted &&
  (field.validationRule.validations ?? []).some((rule) => rule.type === VALIDATION_TYPE.Reference);

/**
 * The paths (`Field`, or `Dto.Field` inside a DTO) of the saved fields with a Reference rule (T8). The import sample
 * leaves them out, since a generic value can never name an existing record.
 */
export function referenceFieldPathsOf(
  fields: readonly IField[] | undefined,
  parentPath = "",
): Set<string> {
  const paths = new Set<string>();
  for (const field of fields ?? []) {
    const path = parentPath ? `${parentPath}.${field.name}` : field.name;
    if (hasReferenceRule(field)) paths.add(path);
    for (const nested of referenceFieldPathsOf(field.fields, path)) paths.add(nested);
  }
  return paths;
}
