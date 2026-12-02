import { NodeGuideTransformMergeV2 } from "@/modules/logic/workflow/components/node-guides";
import { NodeSchemaDefinition } from "@/modules/logic/workflow/components/node-schemas/node-schema.type";
import type { SelectOption } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { deriveMergeHandle, MERGE_MAX_INPUTS, MERGE_MIN_INPUTS, mergeInputCount } from "@/modules/logic/workflow/utils/merge-handles";
import { tStatic } from "@seliseblocks/genesis-os";

const LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE = "logic.workflow.nodes.schemas";
const t = (key: string) => tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, `NODE_SCHEMA_TRANSFORM_MERGE_V2.${key}`);

const DEFAULT_PARAMETERS = { mode: "append", numberInputs: 2, runWhen: "all" };

/** n8n's default "When Field Values Clash" when Clash Handling is added. */
export const MERGE_ADD_SUFFIX = "addSuffix";

type Options = Record<string, unknown>;
type ClashValues = { resolveClash?: unknown; mergeMode?: unknown; overrideEmpty?: unknown };

const isObject = (value: unknown): value is Record<string, unknown> =>
  !!value && typeof value === "object" && !Array.isArray(value);

const optionsOf = (data: Record<string, unknown>): Options => (isObject(data.options) ? data.options : {});

const isCombine = (data: Record<string, unknown>) => data.mode === "combineByPosition";

/** Clash Handling is on when n8n's `options.clashHandling` collection is present. */
export const hasClashHandling = (data: Record<string, unknown>) => isObject(optionsOf(data).clashHandling);

const clashValuesOf = (data: Record<string, unknown>): ClashValues => {
  const clashHandling = optionsOf(data).clashHandling;
  return isObject(clashHandling) && isObject(clashHandling.values) ? clashHandling.values : {};
};

/** n8n's getResolveClashOptions: the list depends on Number of Inputs. */
export const resolveClashOptions = (numberInputs: unknown): SelectOption[] =>
  mergeInputCount(numberInputs) <= 2
    ? [
        { value: MERGE_ADD_SUFFIX, label: t("ALWAYS_ADD_INPUT_NUMBER") },
        { value: "preferInput1", label: t("PREFER_INPUT_1_VERSION") },
        { value: "preferLast", label: t("PREFER_INPUT_2_VERSION") },
      ]
    : [
        { value: MERGE_ADD_SUFFIX, label: t("ALWAYS_ADD_INPUT_NUMBER") },
        { value: "preferInput1", label: t("USE_EARLIEST_VERSION") },
      ];

/** Merging Nested Fields and Minimize Empty Fields: shown, as in n8n, only when the clash is not resolved by suffixes. */
const hideNestedClashFields = (data: Record<string, unknown>) =>
  !isCombine(data) || !hasClashHandling(data) || (clashValuesOf(data).resolveClash ?? MERGE_ADD_SUFFIX) === MERGE_ADD_SUFFIX;

export const NodeSchemaTransformMergeV2: NodeSchemaDefinition = {
  guide: NodeGuideTransformMergeV2,
  schema: {
    type: "merge",
    category: "transform",
    version: "v2",
    parameters: [
      {
        id: "mode",
        type: "select",
        get label() { return t("MODE"); },
        get info() { return t("MODE_INFO"); },
        key: "mode",
        defaultValue: "append",
        options: [
          { value: "append", get label() { return t("APPEND"); } },
          { value: "combineByPosition", get label() { return t("COMBINE_BY_POSITION"); } },
        ],
        // Append has no options: as in n8n, settings that are no longer shown are not saved.
        onChange: (value) => (value === "combineByPosition" ? undefined : { options: undefined }),
      },
      {
        id: "numberInputs",
        type: "number",
        get label() { return t("NUMBER_OF_INPUTS"); },
        get info() { return t("2_TO_10_APPLIES"); },
        key: "numberInputs",
        min: MERGE_MIN_INPUTS,
        max: MERGE_MAX_INPUTS,
        step: 1,
        defaultValue: 2,
        commitOn: "blur",
        // Outside 2 to 10 or a fraction becomes the number Merge uses; an empty value is left alone and means 2.
        onChange: (value) => {
          if (typeof value !== "number" || !Number.isFinite(value)) return;
          const count = mergeInputCount(value);
          if (count !== value) return { numberInputs: count };
        },
      },
      {
        id: "options.clashHandling",
        type: "switch",
        get label() { return t("CLASH_HANDLING"); },
        get info() { return t("CLASH_HANDLING_INFO"); },
        key: "options.clashHandling",
        defaultValue: false,
        hidden: (data) => !isCombine(data),
        // The switch shows the saved collection as on. On adds n8n's collection with its default; off removes it, so the last input wins again.
        onChange: (value, data) => {
          const rest = { ...optionsOf(data) };
          delete rest.clashHandling;
          return { options: value === true ? { ...rest, clashHandling: { values: { resolveClash: MERGE_ADD_SUFFIX } } } : rest };
        },
      },
      {
        id: "options.clashHandling.values.resolveClash",
        type: "select",
        get label() { return t("WHEN_FIELD_VALUES_CLASH"); },
        key: "options.clashHandling.values.resolveClash",
        defaultValue: MERGE_ADD_SUFFIX,
        hidden: (data) => !isCombine(data) || !hasClashHandling(data),
        optionsDependencies: ["numberInputs"],
        options: (data) => Promise.resolve(resolveClashOptions(data.numberInputs)),
        // Adding input numbers hides the nested-field settings; as in n8n, hidden settings are not kept.
        onChange: (value, data) => {
          if (value !== MERGE_ADD_SUFFIX) return;
          return { options: { ...optionsOf(data), clashHandling: { values: { resolveClash: MERGE_ADD_SUFFIX } } } };
        },
      },
      {
        id: "options.clashHandling.values.mergeMode",
        type: "select-with-description",
        get label() { return t("MERGING_NESTED_FIELDS"); },
        get info() { return t("HOW_TO_MERGE_WHEN"); },
        key: "options.clashHandling.values.mergeMode",
        defaultValue: "deepMerge",
        hidden: hideNestedClashFields,
        options: [
          { value: "deepMerge", get label() { return t("DEEP_MERGE"); }, get description() { return t("MERGE_AT_EVERY_LEVEL"); } },
          { value: "shallowMerge", get label() { return t("SHALLOW_MERGE"); }, get description() { return t("MERGE_AT_THE_TOP_LEVEL"); } },
        ],
      },
      {
        id: "options.clashHandling.values.overrideEmpty",
        type: "switch",
        get label() { return t("MINIMIZE_EMPTY_FIELDS"); },
        get info() { return t("WHETHER_TO_OVERRIDE_THE"); },
        key: "options.clashHandling.values.overrideEmpty",
        defaultValue: false,
        hidden: hideNestedClashFields,
      },
      {
        id: "options.includeUnpaired",
        type: "switch",
        get label() { return t("INCLUDE_ANY_UNPAIRED_ITEMS"); },
        get info() { return t("WHETHER_UNPAIRED_ITEMS_SHOULD"); },
        key: "options.includeUnpaired",
        defaultValue: false,
        hidden: (data) => !isCombine(data),
      },
      {
        id: "runWhen",
        type: "select-with-description",
        get label() { return t("RUN_WHEN"); },
        get info() { return t("WHETHER_MERGE_NEEDS_DATA"); },
        key: "runWhen",
        defaultValue: "all",
        options: [
          { value: "all", get label() { return tStatic(LOGIC_WORKFLOW_NODES_SCHEMAS_MODULE, "common:ALL"); }, get description() { return t("OUTPUT_ONLY_WHEN_EVERY"); } },
          { value: "any", get label() { return t("ANY"); }, get description() { return t("OUTPUT_THE_DATA_FROM"); } },
        ],
      },
    ],
    settings: [],
  },
  defaults: {
    parameters: DEFAULT_PARAMETERS,
    settings: {},
  },
  // Every new Merge gets its own parameters and the handle they derive.
  transform: (node) => {
    const parameters = { ...DEFAULT_PARAMETERS };
    return { ...node, parameters, settings: {}, handle: deriveMergeHandle(parameters) };
  },
};
