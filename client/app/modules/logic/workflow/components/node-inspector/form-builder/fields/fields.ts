import { FieldComponentProps, FormFieldType } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { ArrayField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/array-field";
import { CheckboxField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/checkbox-field";
import { JsonCodeEditor } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/json-code-editor-field";
import { GraphqlCodeEditor } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/graphql-code-editor-field";
import { CodeEditorField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/code-editor-field";
import { KeyValuePairsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/key-value-pairs-field";
import { KeyValueTableField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/key-value-table-field";
import { KeyTypeValueField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/key-type-value-field";
import { NumberField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/number-field";
import { RadioField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/radio-field";
import { SelectField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/select-field";
import { SelectWithDescriptionField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/select-with-description-field";
import { MultiselectField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/multiselect-field";
import { ConditionalMultiselectField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/conditional-multiselect-field";
import { SwitchField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/switch-field";
import { TextField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/text-field";
import { TextareaField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/textarea-field";
import { ExpressionInputField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/expression-input-field";
import { ExpressionListField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/expression-list-field";
import { PathListField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/path-list-field";
import { FixedKeyValuePairsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/fixed-key-value-pairs-field";
import { DisplayField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/display-field";
import { ConditionsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/conditions-field";
import { SchemaFieldsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/schema-fields-field";
import { SchemaFieldPickerField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/schema-field-picker-field";
import { TabWithTextField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/tab-with-text-field";
import { CalloutAccordionDisplayField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/callout-accordion-display-field";
import { SplitOutFieldsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/split-out-fields-field";
import { CommaListField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/comma-list-field";
import { ReadonlyDetailsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/readonly-details-field";
import { LinkField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/link-field";
import { SwitchRulesField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/switch-rules-field";
import { FilterConditionsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/filter-conditions-field";
import { JsonFieldsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/json-fields-field";
import { SearchableSelectField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/searchable-select-field";
import { RestPathField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/rest-path-field";

/**
 * Registry of all field components mapped by their field type.
 * Add or override field components here to customize form rendering.
 */
export const FIELD_COMPONENTS_REGISTRY: Record<
  FormFieldType,
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  React.ComponentType<FieldComponentProps<any>>
> = {
  text: TextField,
  textarea: TextareaField,
  number: NumberField,
  checkbox: CheckboxField,
  switch: SwitchField,
  radio: RadioField,
  select: SelectField,
  "select-with-description": SelectWithDescriptionField,
  multiselect: MultiselectField,
  "conditional-multiselect": ConditionalMultiselectField,
  "json-code-editor": JsonCodeEditor,
  "graphql-code-editor": GraphqlCodeEditor,
  "code-editor": CodeEditorField,
  "key-value-pairs": KeyValuePairsField,
  "key-value-table": KeyValueTableField,
  "fixed-key-value-pairs": FixedKeyValuePairsField,
  "key-type-value-pairs": KeyTypeValueField,
  conditions: ConditionsField,
  "switch-rules": SwitchRulesField,
  "filter-conditions": FilterConditionsField,
  array: ArrayField,
  "expression-list": ExpressionListField,
  "path-list": PathListField,
  expression: ExpressionInputField,
  display: DisplayField,
  "schema-fields": SchemaFieldsField,
  "schema-field-picker": SchemaFieldPickerField,
  "tab-with-text": TabWithTextField,
  "callout-accordion-display": CalloutAccordionDisplayField,
  "split-out-fields": SplitOutFieldsField,
  "comma-list": CommaListField,
  "readonly-details": ReadonlyDetailsField,
  link: LinkField,
  "json-fields": JsonFieldsField,
  "searchable-select": SearchableSelectField,
  "rest-path": RestPathField,
};

// DEADCODE 2026-07-29: extension hook with no callers in client, e2e or tests; commented pending review
// /**
//  * Register a custom field component for a specific field type.
//  * This allows you to override default field components or add new ones.
//  *
//  * @param fieldType - The type of field to register
//  * @param component - The React component to use for this field type
//  */
// export const registerFieldComponent = (
//   fieldType: FormFieldType,
//   component: React.ComponentType<FieldComponentProps<unknown>>,
// ) => {
//   FIELD_COMPONENTS_REGISTRY[fieldType] = component;
// };
