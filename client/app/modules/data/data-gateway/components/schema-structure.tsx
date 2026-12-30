import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { ScrollArea } from "@/components/ui-kits/scroll-area/scroll-area";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useFieldArray, useForm } from "react-hook-form";
import { readonlyPropertyNames } from "@/modules/data/data-gateway/constants/input-restrictions";
import {
  IField,
  IFieldDefaultValue,
  IFieldValidationRule,
  ISchemaDetails,
  IUpdateSchemaStructure,
} from "@/modules/data/data-gateway/models/data-service";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { FieldAccessTarget } from "@/modules/data/data-gateway/models/schema-access.types";
import { sanitizeRuleSet } from "@/modules/data/data-gateway/utils/schema-access.utils";
import SchemaAccessControlDrawer from "@/modules/data/data-gateway/components/schema-access-control-drawer";
import { SchemaPreviewDrawer } from "@/modules/data/data-gateway/components/schema-preview-drawer";
import { SchemaFieldValidationDrawer } from "@/modules/data/data-gateway/components/schema-fields-validation/schema-field-validation-drawer";
import { DefaultValueDrawer } from "@/modules/data/data-gateway/components/default-value/default-value-drawer";
import { SchemaIndexesTab } from "@/modules/data/data-gateway/components/schema-indexes/schema-indexes-tab";
import { mapIndexRelatedErrorMessage } from "@/modules/data/data-gateway/utils/schema-index.utils";
import { mapSchemaSaveError } from "@/modules/data/data-gateway/utils/schema-structure-save-errors";
import { useQueryClient } from "@tanstack/react-query";
import { useProjectStore, type TFunction } from "@seliseblocks/genesis-os";
import { InfoCard } from "@/modules/data/data-gateway/components/info-card";
import { defaultProperty, PropertyRow } from "@/modules/data/data-gateway/models/schema-structure.types";
import { useBulkOperations } from "@/modules/data/data-gateway/hooks/use-bulk-operations";
import { useSchemaPreview } from "@/modules/data/data-gateway/hooks/use-schema-preview";
import { useDtoPreviewMap } from "@/modules/data/data-gateway/hooks/use-dto-preview-map";
import {
  isSchemaNotFound,
  refreshSchemaLists,
  removeSchemaDetails,
  usePendingSchemaIds,
  useRawIntrospectionQuery,
  useUpdateSchemaStructure,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import { schemaLiveState } from "@/modules/data/data-gateway/utils/schema-live-state";
import { useRestSchemas } from "@/modules/data/data-gateway/components/rest-playground/use-rest-schemas";
import { SchemaDesktopRow } from "@/modules/data/data-gateway/components/schema-structure/schema-desktop-row";
import { SchemaMobileCard } from "@/modules/data/data-gateway/components/schema-structure/schema-mobile-card";
import { SchemaChangeReview } from "@/modules/data/data-gateway/components/schema-structure/schema-change-review";
import { SchemaDirtyBar } from "@/modules/data/data-gateway/components/schema-structure/schema-dirty-bar";
import { SchemaStructureHeader } from "@/modules/data/data-gateway/components/schema-structure/schema-structure-header";
import { SchemaStructureTableSkeleton } from "@/modules/data/data-gateway/components/schema-structure-table-skeleton";
import { Plus } from "lucide-react";
import { useReadonlyExpanded } from "@/modules/data/data-gateway/hooks/use-readonly-expanded";
import { SchemaDataTab } from "@/modules/data/data-gateway/components/schema-data";
import { referenceFieldPathsOf } from "@/modules/data/data-gateway/components/schema-data/import-data/reference-fields";
import { ChildSchemaExpandableContent } from "@/modules/data/data-gateway/components/child-schema-expandable-content";
import { NestedTreeRowView, type NestedRowActions } from "@/modules/data/data-gateway/components/schema-structure/property-tree";
import { useNestedTree, type TreeRoot } from "@/modules/data/data-gateway/hooks/use-nested-tree";
import {
  EVERYTHING_EXPANDED,
  NOTHING_EXPANDED,
  isPathExpanded,
  selfReferenceReason,
  togglePath,
  type TreeExpansion,
} from "@/modules/data/data-gateway/utils/nested-tree.util";
import { buildValidationFieldName } from "@/modules/data/data-gateway/utils/schema-normalization";
import { diffSchemaFields } from "@/modules/data/data-gateway/utils/schema-diff";

/**
 * React Hook Form's row id is bookkeeping, not part of a field's values.
 * Carrying it into a duplicate gives the new row the source's identity, and the
 * review diff then sees nothing added.
 */
const omitFieldArrayId = <T extends { id?: string }>(row: T) => {
  const { id: _rowId, ...values } = row;
  return values;
};
import { findChildSchemaByType } from "@/modules/data/data-gateway/utils/schema-structure.utils";
import { useT } from "@seliseblocks/genesis-os/i18n";

const FIELD_ON_SCHEMANAME_KEY = "SCHEMA_STRUCTURE.FIELD_ON_SCHEMANAME";

/** Names of the saved schema's fields marked PII; the Data tab's edit drawer never reads or shows their values. */
const piiFieldNamesOf = (fields: IField[] | undefined): ReadonlySet<string> =>
  new Set((fields ?? []).filter((field) => field.isPIIData).map((field) => field.name));

/**
 * Radix ScrollArea only scrolls sideways when a horizontal scrollbar is mounted, so the
 * top-level region opts into one for edit mode's wide table. Embedded (child) schema uses
 * native overflow.
 */
/** "Save 1 change" / "Save 3 changes" for the save confirmation. */
const saveChangesTitle = (count: number, tx: TFunction) =>
  count === 1 ? tx("SCHEMA_STRUCTURE.SAVE_1_CHANGE") : tx("SCHEMA_STRUCTURE.SAVE_COUNT_CHANGES", { count });

function SchemaTableScrollRegion({
  embedded,
  children,
}: {
  embedded: boolean;
  children: ReactNode;
}) {
  if (embedded) {
    return (
      <div className="flex min-h-0 w-full min-w-0 flex-col overflow-auto overscroll-x-contain scrollbar-gutter-stable">
        {children}
      </div>
    );
  }
  return (
    <ScrollArea className="min-h-0 flex-1 scrollbar-gutter-stable" horizontalScrollbar>
      {children}
    </ScrollArea>
  );
}

/** Which Rules-column panel is open, and for which property (its qualified name). */
export interface InspectedRule {
  panel: "validation" | "default";
  fieldName: string;
}

interface SchemaStructureTableProps extends ISchemaDetails {
  isLoading?: boolean;
  /** The docked inspector's current target, so its row and button show as open. */
  inspectedRule?: InspectedRule | null;
  /** Use div instead of form when rendered inside Entity table expandable */
  disableFormElement?: boolean;
  /** Hide Attribute tab, Preview, Edit when inside Entity/All expandable (Child tab keeps full UI) */
  compactView?: boolean;
  /** Root schema ID for validation API (always the top-level schema being edited) */
  rootSchemaId?: string;
  /** Ancestor path for multi-level nesting (e.g. ["B", "C"] for A.B.C.password) */
  ancestorPath?: string[];
  /** @deprecated Use rootSchemaId + ancestorPath. Parent schema ID when nested. */
  parentSchemaId?: string;
  /** @deprecated Use ancestorPath. Parent property name when nested (e.g. "Assignee") */
  parentPropertyName?: string;
  /** When true, the Access | Validation column is hidden (propagated from parent Child tab) */
  hideAccessValidation?: boolean;
  /** Root entity schema name for policy GET/create (nested child tables use parent name) */
  policyEntitySchemaName?: string;
  /** Navigate to this schema in the main editor (sidebar). Used for embedded child empty state. */
  onOpenStandaloneSchemaEditor?: (schemaId: string) => void;
  /**
   * Hand field access to a docked inspector instead of opening the drawer.
   * Only the top-level table gets this; nested child tables keep the drawer,
   * since they render inside a row and have nowhere to dock a panel.
   */
  onOpenFieldAccess?: (target: {
    fieldNames: string[];
    subject: string;
    context: string;
  }) => void;
  /**
   * Hand field validation to a docked inspector instead of opening the
   * drawer. Same split as `onOpenFieldAccess`, for the same reason.
   */
  onOpenFieldValidation?: (target: {
    fieldName: string;
    subject: string;
    context: string;
    schemaName: string;
    validationRule?: IFieldValidationRule | null;
    /** The property's type, enum values and whether it is a list: decide which rule types the panel offers. */
    fieldType: string;
    enumValues?: string[];
    isArray?: boolean;
  }) => void;
  /**
   * Hand a field's default value to the docked inspector instead of opening
   * the drawer. Same split as `onOpenFieldValidation`.
   */
  onOpenFieldDefault?: (target: {
    fieldName: string;
    subject: string;
    context: string;
    schemaName: string;
    fieldType: string;
    isArray: boolean;
    enumValues?: string[];
    defaultValue?: IFieldDefaultValue | null;
  }) => void;
  /**
   * Preview drawer open state, lifted so a host can put its own trigger
   * elsewhere (the "Preview" button now sits beside Schema Access, in
   * SchemaBasicInfo — a sibling component). Falls back to internal state
   * when omitted, so the embedded (nested child table) caller — which has
   * nowhere to put that trigger and never opens this drawer — doesn't need
   * to pass anything.
   */
  isPreviewOpen?: boolean;
  onPreviewOpenChange?: (open: boolean) => void;
  /**
   * Fires when Edit is clicked to *enter* edit mode (not on the Cancel that
   * later leaves it). A docked access/validation inspector points at a
   * field's current row, which edit mode can reshuffle or remove — the host
   * closes it on the way in rather than leaving it pointed at something
   * that's mid-edit or gone.
   */
  onEnterEditMode?: () => void;
  /**
   * A save found the schema gone (404, e.g. deleted in another tab): the host clears its selection.
   * Only the top-level table can save, so only it passes this.
   */
  onSchemaGone?: () => void;
}

export default function SchemaStructureTable(props: SchemaStructureTableProps) {
  const { t: tx } = useT("data.gateway.schema");
  const {
    isLoading,
    disableFormElement,
    compactView,
    rootSchemaId,
    ancestorPath,
    parentPropertyName,
    hideAccessValidation,
    policyEntitySchemaName,
    onOpenStandaloneSchemaEditor,
    onOpenFieldAccess,
    onOpenFieldValidation,
    onOpenFieldDefault,
    inspectedRule = null,
    isPreviewOpen,
    onPreviewOpenChange,
    onEnterEditMode,
    onSchemaGone,
    ...schemaDetails
  } = props;

  const effectivePolicySchemaName =
    policyEntitySchemaName ?? schemaDetails.schemaName;
  const resolvedRootSchemaId = rootSchemaId ?? schemaDetails.id;
  const resolvedAncestorPath =
    ancestorPath ?? (parentPropertyName ? [parentPropertyName] : []);
  const isEmbedded = compactView ?? false;
  const schemaType = schemaDetails.schemaType;
  const queryClient = useQueryClient();
  const { mutateAsync, isPending: isSaving } = useUpdateSchemaStructure();
  const {
    control,
    register,
    handleSubmit,
    reset,
    watch,
    setValue,
    formState: { isValid, isDirty, errors },
  } = useForm({
    mode: "onChange",
    defaultValues: {
      properties: [] as IField[],
    },
  });

  const projectKey = useProjectStore().selectedProject?.tenantId || "";

  const { fields, append, remove, insert } = useFieldArray({
    control,
    name: "properties",
  });
  const [isReadonlyExpanded] = useReadonlyExpanded();

  const originalFieldNamesRef = useRef<string[]>([]);
  /** The rows exactly as loaded, so cancelling restores them rather than guessing. */
  const originalRowsRef = useRef<IField[]>([]);
  /**
   * RHF row id → the field as it was when edit mode opened. Names and indexes
   * both move during an edit; the id does not, which is the only way to tell a
   * rename from a delete plus an add.
   */
  const originalByIdRef = useRef<Record<string, Partial<IField>>>({});
  const previousFieldsHashRef = useRef<string>("");
  const [isEditMode, setIsEditMode] = useState(false);
  const [isEditConfirmationModalOpen, setIsEditConfirmationModalOpen] =
    useState(false);
  const [pendingPayload, setPendingPayload] = useState<IUpdateSchemaStructure>({
    fields: [],
    schemaDefinitionItemId: schemaDetails.id,
    deletableFieldNames: [],
    projectKey,
  });

  const [activeTab, setActiveTab] = useState<"attribute" | "data" | "indexes">(
    "attribute",
  );

  useEffect(() => {
    setActiveTab("attribute");
    setExpandedRowIndex(null);
    setTreeExpansion(NOTHING_EXPANDED);
  }, [schemaDetails.id]);
  const [internalPreviewOpen, setInternalPreviewOpen] = useState(false);
  const isPreviewDrawerOpen = isPreviewOpen ?? internalPreviewOpen;
  const setIsPreviewDrawerOpen = onPreviewOpenChange ?? setInternalPreviewOpen;
  const [isPropertyAccessDrawerOpen, setIsPropertyAccessDrawerOpen] =
    useState(false);
  const [isValidationDrawerOpen, setIsValidationDrawerOpen] = useState(false);
  const [currentValidationFieldName, setCurrentValidationFieldName] = useState<
    string | null
  >(null);
  const [currentValidationRule, setCurrentValidationRule] =
    useState<IFieldValidationRule | null>(null);
  const [currentValidationFieldMeta, setCurrentValidationFieldMeta] =
    useState<{ fieldType: string; enumValues?: string[]; isArray?: boolean }>({ fieldType: "String" });
  // The drawer form of the default-value panel (mobile and nested child tables).
  const [currentDefaultTarget, setCurrentDefaultTarget] = useState<{
    fieldName: string;
    fieldType: string;
    isArray: boolean;
    enumValues?: string[];
    defaultValue: IFieldDefaultValue | null;
  } | null>(null);
  const [currentAccessFieldTarget, setCurrentAccessFieldTarget] =
    useState<FieldAccessTarget | null>(null);
  const [currentAccessDrawerTitle, setCurrentAccessDrawerTitle] =
    useState(() => tx("SCHEMA_STRUCTURE.MANAGE_ACCESS"));
  const [openTypePopoverIndex, setOpenTypePopoverIndex] = useState<
    number | null
  >(null);
  const [openMobileTypePopoverIndex, setOpenMobileTypePopoverIndex] = useState<
    number | null
  >(null);
  // Mobile cards open one child panel at a time; the desktop table opens any number of tree branches.
  const [expandedRowIndex, setExpandedRowIndex] = useState<number | null>(null);
  const [treeExpansion, setTreeExpansion] = useState<TreeExpansion>(NOTHING_EXPANDED);
  const addPropertyScroll = useRef<HTMLTableSectionElement | null>(null);

  const handleToggleExpand = (index: number) => {
    setExpandedRowIndex((prev) => (prev === index ? null : index));
  };

  const { searchText, debouncedSetSearchText, schemaItems, dtoPreviewMap } =
    useDtoPreviewMap(projectKey);

  const {
    data: rawIntrospection,
    isPending: isGatewayIntrospectionPending,
    isFetching: isGatewayIntrospectionFetching,
  } = useRawIntrospectionQuery({
    projectKey,
    enabled: !!projectKey,
  });

  // The preview's REST samples: DTO-typed fields take their children from the project's schemas.
  const { allSchemas } = useRestSchemas(projectKey);
  const pendingSchemaIds = usePendingSchemaIds(projectKey);
  const savedPiiFieldNames = useMemo(() => piiFieldNamesOf(schemaDetails.fields), [schemaDetails.fields]);
  const savedReferenceFieldPaths = useMemo(() => referenceFieldPathsOf(schemaDetails.fields), [schemaDetails.fields]);

  const bulkOperations = useBulkOperations({
    fields,
    properties: watch("properties"),
    insert,
    remove,
    readonlyPropertyNames,
    schemaType: schemaType,
  });
  const properties = watch("properties");
  /**
   * What this edit will do, by row id rather than by name — a rename reads as a
   * delete plus an add to the API, and that is worth saying out loud before it
   * is saved.
   */
  const schemaDiff = diffSchemaFields({
    originalById: originalByIdRef.current,
    rows: fields.map((field, index) => ({
      id: field.id,
      ...(properties[index] ?? {}),
    })),
  });
  const { previewData, templateFields } = useSchemaPreview(
    properties,
    dtoPreviewMap,
    {
      rawIntrospection,
      schemaName: schemaDetails?.schemaName,
    },
  );

  useEffect(() => {
    // Compute a hash of fields to avoid unnecessary form resets when only the
    // array reference changes (e.g. after validation API refetches schema details).
    // Include the complete recursive hierarchy. Child metadata can change while
    // the parent field itself remains unchanged, and the expanded editor must
    // reset from that refreshed nested response.
    const fieldsHash = JSON.stringify(schemaDetails.fields ?? []);
    if (fieldsHash === previousFieldsHashRef.current) {
      return; // fields content unchanged — skip reset to preserve expanded state
    }
    previousFieldsHashRef.current = fieldsHash;

    if (schemaDetails.fields?.length) {
      const readonlyFields: IField[] = [];
      const editableFields: IField[] = [];

      schemaDetails.fields.forEach((field) => {
        if (
          schemaDetails?.schemaType === 1 &&
          readonlyPropertyNames.includes(field.name)
        ) {
          readonlyFields.push(field);
        } else {
          editableFields.push(field);
        }
      });

      readonlyFields.sort(
        (a, b) =>
          readonlyPropertyNames.indexOf(a.name) -
          readonlyPropertyNames.indexOf(b.name),
      );

      const sortedFields = [...readonlyFields, ...editableFields];

      reset({
        properties: sortedFields,
      });

      originalFieldNamesRef.current = sortedFields.map((f) => f.name);
      originalRowsRef.current = sortedFields;
    } else {
      const emptyRows = isEmbedded ? [] : [defaultProperty];
      reset({ properties: emptyRows });
      originalFieldNamesRef.current = [];
      originalRowsRef.current = emptyRows;
    }

    originalByIdRef.current = {};
    setIsEditMode(false);
    bulkOperations.setSelectedRows({});
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schemaDetails.fields, schemaType, reset, isEmbedded]);

  // Rebuild bulk access targets when schema details change
  useEffect(() => {
    if (
      bulkOperations.selectedFieldNames.length > 0 &&
      schemaDetails.fields?.length
    ) {
      const updatedTargets = bulkOperations.selectedFieldNames
        .map((fieldName) => {
          const field = schemaDetails.fields.find((f) => f.name === fieldName);
          if (!field) return null;

          return {
            name: fieldName,
            readAccess: field.readAccess
              ? sanitizeRuleSet(field.readAccess)
              : undefined,
            writeAccess: field.writeAccess
              ? sanitizeRuleSet(field.writeAccess)
              : undefined,
            deleteAccess: field.deleteAccess
              ? sanitizeRuleSet(field.deleteAccess)
              : undefined,
          };
        })
        .filter(Boolean) as FieldAccessTarget[];

      if (updatedTargets.length > 0) {
        bulkOperations.setBulkAccessTargets((prev) => {
          if (!prev || prev.length !== updatedTargets.length) {
            return updatedTargets;
          }

          const hasChanged = prev.some((prevTarget, index) => {
            const newTarget = updatedTargets[index];
            if (!newTarget) return true;

            return (
              prevTarget.name !== newTarget.name ||
              JSON.stringify(prevTarget.readAccess) !==
                JSON.stringify(newTarget.readAccess) ||
              JSON.stringify(prevTarget.writeAccess) !==
                JSON.stringify(newTarget.writeAccess) ||
              JSON.stringify(prevTarget.deleteAccess) !==
                JSON.stringify(newTarget.deleteAccess)
            );
          });

          return hasChanged ? updatedTargets : prev;
        });
      }
    }
  }, [schemaDetails.fields, bulkOperations.selectedFieldNames, bulkOperations]);

  const onSubmit = (data: { properties: PropertyRow[] }) => {
    // Whatever submitted the form, nothing is sent while a save is still in flight, or when no
    // property is left: the server refuses an empty structure (Fields_Are_Required) every time.
    if (isSaving || data.properties.length === 0) return;
    const currentNames = data.properties.map((p) => p.name);
    const deletedNames = originalFieldNamesRef.current.filter(
      (name) => !currentNames.includes(name),
    );

    const payload: IUpdateSchemaStructure = {
      fields: data.properties,
      schemaDefinitionItemId: schemaDetails.id,
      deletableFieldNames: deletedNames,
      projectKey,
    };

    setPendingPayload(payload);
    setIsEditConfirmationModalOpen(true);
  };

  const handleSchemaSave = () => {
    setIsEditConfirmationModalOpen(false);
    saveSchemaStructure(pendingPayload);
  };

  const clearPendingPayload = () =>
    setPendingPayload({
      fields: [],
      schemaDefinitionItemId: schemaDetails.id,
      deletableFieldNames: [],
      projectKey: projectKey,
    });

  /** A save that threw: every HTTP error is handled here, so none is left as an unhandled rejection. */
  const handleSaveError = (error: unknown) => {
    if (isSchemaNotFound(error)) {
      // The schema is gone: nothing left to edit. Leave edit mode as Cancel does, let the host drop the
      // selection, and only then forget its details, so the details view doesn't fetch it again.
      showErrorToast({ errors: tx("SCHEMA_DETAILS_PAGE.SCHEMA_NO_LONGER_EXISTS") });
      discardEdits();
      clearPendingPayload();
      onSchemaGone?.();
      removeSchemaDetails(queryClient, schemaDetails.id, projectKey);
      refreshSchemaLists(queryClient, projectKey);
      return;
    }
    // Any other failure keeps edit mode and the unsaved rows, so the user can fix and retry.
    showErrorToast({ errors: mapSchemaSaveError(error) });
  };

  const saveSchemaStructure = async (payload: IUpdateSchemaStructure) => {
    let res: Awaited<ReturnType<typeof mutateAsync>>;
    try {
      res = await mutateAsync(payload);
    } catch (error) {
      handleSaveError(error);
      return;
    }

    if (res.isSuccess) {
      showSuccessToast({ description: tx("SCHEMA_STRUCTURE.SCHEMA_UPDATED_SUCCESSFULLY") });
      setIsEditMode(false);
      bulkOperations.setSelectedRows({});
      clearPendingPayload();
      addPropertyScroll.current?.scrollIntoView({
        behavior: "smooth",
        block: "start",
      });
    } else {
      // A field the user tried to delete is referenced by an existing index (Phase 1's
      // FIELD_USED_BY_INDEX guard) surfaces via `message`, not `errors` — map it explicitly
      // so this doesn't fall through to a generic "unexpected error" toast.
      const mapped = mapIndexRelatedErrorMessage(res);
      showErrorToast({ errors: mapped ?? res.errors });
    }
  };

  /**
   * Opens a property's validations. `qualifiedName` is its full dotted path from the root entity
   * (Address.Geo.Lat); `field` is the property itself, which a nested one can't be looked up from
   * this table's own fields.
   */
  const openValidationFor = (qualifiedName: string, field: IField | undefined, validationRule?: IFieldValidationRule | null) => {
    const fieldMeta = { fieldType: field?.type ?? "String", enumValues: field?.enumValues, isArray: field?.isArray ?? false };

    if (onOpenFieldValidation) {
      onOpenFieldValidation({
        fieldName: qualifiedName,
        subject: qualifiedName,
        context: tx(FIELD_ON_SCHEMANAME_KEY, { schemaName: schemaDetails.schemaName }),
        schemaName: schemaDetails.schemaName,
        validationRule: validationRule ?? null,
        ...fieldMeta,
      });
      return;
    }

    setCurrentValidationFieldMeta(fieldMeta);
    setCurrentValidationFieldName(qualifiedName);
    setCurrentValidationRule(validationRule ?? null);
    setIsValidationDrawerOpen(true);
  };

  const handleOpenValidationDrawer = (
    fieldName: string,
    validationRule?: IFieldValidationRule | null,
  ) =>
    openValidationFor(
      buildValidationFieldName(resolvedAncestorPath, fieldName),
      schemaDetails.fields?.find((f) => f.name === fieldName),
      validationRule,
    );

  /** Opens a property's default value; same arguments as `openValidationFor`. */
  const openDefaultFor = (qualifiedName: string, field: IField | undefined, defaultValue?: IFieldDefaultValue | null) => {
    const target = {
      fieldName: qualifiedName,
      fieldType: field?.type ?? "String",
      isArray: field?.isArray ?? false,
      enumValues: field?.enumValues,
      defaultValue: defaultValue ?? null,
    };

    if (onOpenFieldDefault) {
      onOpenFieldDefault({
        ...target,
        subject: qualifiedName,
        context: tx(FIELD_ON_SCHEMANAME_KEY, { schemaName: schemaDetails.schemaName }),
        schemaName: schemaDetails.schemaName,
      });
      return;
    }

    setCurrentDefaultTarget(target);
  };

  const handleOpenDefaultDrawer = (fieldName: string, defaultValue?: IFieldDefaultValue | null) =>
    openDefaultFor(
      buildValidationFieldName(resolvedAncestorPath, fieldName),
      schemaDetails.fields?.find((f) => f.name === fieldName),
      defaultValue,
    );

  /** Opens a property's access: the docked inspector when the page has one, else the drawer. */
  const openAccessFor = (qualifiedName: string, fieldTarget: FieldAccessTarget | undefined, title: string) => {
    if (onOpenFieldAccess && qualifiedName) {
      onOpenFieldAccess({
        fieldNames: [qualifiedName],
        subject: qualifiedName,
        context: tx(FIELD_ON_SCHEMANAME_KEY, { schemaName: schemaDetails.schemaName }),
      });
      return;
    }

    setCurrentAccessFieldTarget(fieldTarget ?? null);
    setCurrentAccessDrawerTitle(title);
    setIsPropertyAccessDrawerOpen(true);
  };

  /**
   * Leaves edit mode without saving. Cancelling used to put the original names back onto the current
   * rows by index, so a delete anywhere but the end left every later row wearing its neighbour's name.
   * Restore the rows that were loaded instead.
   */
  const discardEdits = () => {
    reset({ properties: originalRowsRef.current });
    originalByIdRef.current = {};
    bulkOperations.setSelectedRows({});
    setIsEditMode(false);
  };

  const handleEditToggle = () => {
    if (isEditMode) {
      discardEdits();
      return;
    }

    // Captured without a reset, so these ids are the ones the live rows carry.
    originalByIdRef.current = Object.fromEntries(
      fields.map((field, index) => [field.id, { ...(properties[index] ?? {}) }]),
    );
    setExpandedRowIndex(null);
    setTreeExpansion(NOTHING_EXPANDED);
    setIsEditMode(true);
    onEnterEditMode?.();
  };

  const handleSelectAll = (checked: boolean) => {
    if (checked) {
      const newSelectedRows: Record<string, boolean> = {};
      fields.forEach((field) => {
        newSelectedRows[field.id] = true;
      });
      bulkOperations.setSelectedRows(newSelectedRows);
    } else {
      bulkOperations.setSelectedRows({});
    }
  };

  // ── The nested-property tree (desktop table, view mode) ──
  const lineageRoot = schemaDetails.schemaName;
  /** The object properties of this table that are open: `null` reason means the row can open. */
  const treeTargets = (schemaDetails.fields ?? []).flatMap((field) => {
    const childSchema = findChildSchemaByType(schemaItems, field.type);
    return childSchema ? [{ field, childSchema, blockedReason: selfReferenceReason(childSchema, [lineageRoot]) }] : [];
  });
  const isRowHidden = (name: string) => schemaType === 1 && readonlyPropertyNames.includes(name) && !isReadonlyExpanded;
  const treeRoots: TreeRoot[] = isEditMode
    ? []
    : treeTargets
        .filter(({ field, blockedReason }) => !blockedReason && !isRowHidden(field.name) && isPathExpanded(treeExpansion, field.name))
        .map(({ field, childSchema }) => ({ path: field.name, field, childSchema }));
  const nestedRowsByRoot = useNestedTree({
    roots: treeRoots,
    lineage: lineageRoot,
    expansion: treeExpansion,
    schemaItems,
    projectKey,
  });
  const treeActions: NestedRowActions = {
    onToggle: (path) => setTreeExpansion((current) => togglePath(current, path)),
    onOpenAccess: (path, field) => {
      const qualified = buildValidationFieldName(resolvedAncestorPath, path);
      openAccessFor(
        qualified,
        { name: qualified, readAccess: field.readAccess, writeAccess: field.writeAccess, deleteAccess: field.deleteAccess },
        tx("SCHEMA_STRUCTURE.ACCESS_FOR_QUALIFIED", { qualified }),
      );
    },
    onOpenValidation: (path, field) =>
      openValidationFor(buildValidationFieldName(resolvedAncestorPath, path), field, field.validationRule ?? null),
    onOpenDefault: (path, field) =>
      openDefaultFor(buildValidationFieldName(resolvedAncestorPath, path), field, field.defaultValue ?? null),
  };
  /** The inspector's open panel when it is for `path` (a property of this table, or nested under one). */
  const activeRuleFor = (path: string) =>
    inspectedRule && buildValidationFieldName(resolvedAncestorPath, path) === inspectedRule.fieldName ? inspectedRule.panel : null;

  // Loading State
  if (isLoading) {
    return <SchemaStructureTableSkeleton />;
  }

  const totalFieldLength = Object.keys(previewData).length;
  const readonlyFieldsCount =
    schemaType === 1
      ? properties.filter((p) => readonlyPropertyNames.includes(p.name)).length
      : 0;
  const customFieldsCount =
    schemaType === 1 ? fields.length - readonlyFieldsCount : 0;
  const showEmptyState =
    (totalFieldLength === 0 || totalFieldLength === readonlyFieldsCount) &&
    !isEditMode;
  const showEmptyCustomPropertiesHeader =
    schemaType === 1 && customFieldsCount === 0;
  const isChildTabOnly = (schemaType as number) === 2 && !isEmbedded;
  const shouldHideAccessValidation = hideAccessValidation || isChildTabOnly;
  const hasDesktopColumns = totalFieldLength > 0 || isEditMode;
  /**
   * IsArray, IsPII and IsUnique were a column each. They are one Flags column
   * now, and Rules is hidden while editing because every control in it is
   * disabled there — so both modes land on the same handful of columns.
   */
  const showRulesColumn = !isEditMode && !shouldHideAccessValidation;
  const visibleColumnCount =
    5 + (isEditMode ? 2 : 0) + (showRulesColumn ? 1 : 0);
  // "Required" is the widest header word in its column by far, and only had
  // its own cell's padding standing between it and "Flags" — at these widths
  // that read as one run-on "RequiredFlags". Widened at Description's
  // expense, which has the most room to give up.
  // Rules holds two fixed-size icon buttons (~60px) plus cell padding — at
  // 11% it had no margin left once the docked access inspector narrows this
  // table, and the validation button got clipped rather than rendering in
  // full. Widened at Description's expense, same trade as the Required fix.
  const desktopColumnWidths = isEditMode
    ? // Edit mode: every column but Description is sized to its control, so each
      // gap between controls is just the shared cell padding — even and the same
      // everywhere. Description takes whatever width is left (and gives it up
      // first when the access panel docks beside the table).
      ["44px", "260px", "220px", "128px", "152px", "auto", "52px"]
    : showRulesColumn
      ? ["22%", "16%", "12%", "14%", "21%", "15%"]
      : ["24%", "18%", "13%", "15%", "30%"];
  const emptyStateMobile =
    (totalFieldLength === readonlyFieldsCount || totalFieldLength === 0) &&
    !isEditMode;

  const EmptySchemaPropertyState = () => {
  const { t: tx } = useT("data.gateway.schema");
    if (isEmbedded) {
      return (
        <div
          className={cn(
            "flex w-full flex-1 flex-col items-center justify-center px-4 py-10",
            isReadonlyExpanded && "py-8",
          )}
        >
          <div className="flex max-w-md flex-col items-center justify-center space-y-4 text-center">
            <div className="space-y-2">
              <h3 className="wrap-break-word text-base font-semibold leading-snug text-foreground sm:text-lg">
                <span className="font-medium">{schemaDetails.schemaName}</span>{" "}
                {tx("SCHEMA_STRUCTURE.DOESN_T_HAVE_ANY")}{" "}
                {schemaType === 1 ? tx("SCHEMA_STRUCTURE.CUSTOM_PROPERTY") : tx("SCHEMA_STRUCTURE.PROPERTY_LOWERCASE")} {tx("SCHEMA_STRUCTURE.YET")}
              </h3>
              <p className="text-sm text-muted-foreground">
                {tx("SCHEMA_STRUCTURE.NESTED_CHILD_SCHEMAS_CANNOT_BE_EDITED")}
              </p>
            </div>
            {onOpenStandaloneSchemaEditor && schemaDetails.id ? (
              <Button
                type="button"
                className="gap-2"
                onClick={() => onOpenStandaloneSchemaEditor(schemaDetails.id)}
              >
                {tx("SCHEMA_STRUCTURE.OPEN_CHILD_SCHEMA")}
              </Button>
            ) : null}
          </div>
        </div>
      );
    }

    return (
      <div className="flex min-h-0 flex-1 items-center justify-center py-12">
        <div className="flex flex-col items-center justify-center space-y-4 text-center">
          <div className="space-y-2">
            <h3 className="wrap-break-word px-2 text-center text-base font-semibold leading-snug text-foreground sm:text-lg">
              {tx("SCHEMA_STRUCTURE.THIS_SCHEMA_DOESN_T_HAVE_ANY")}{" "}
              {schemaType === 1 ? tx("SCHEMA_STRUCTURE.CUSTOM_PROPERTY") : tx("SCHEMA_STRUCTURE.PROPERTY_LOWERCASE")} {tx("SCHEMA_STRUCTURE.YET_CLICK_ADD_PROPERTY_TO_SET")}
            </h3>
          </div>
          <Button
            className="gap-2"
            onClick={() => {
              handleEditToggle();
              // A schema with no fields is already holding one blank row from
              // load; appending on top of it would open the editor on two.
              const hasBlankPlaceholder =
                properties.length === 1 && !properties[0]?.name;
              if (!hasBlankPlaceholder) append({ ...defaultProperty });
              setTimeout(() => {
                addPropertyScroll.current?.scrollIntoView({
                  behavior: "smooth",
                  block: "end",
                  inline: "nearest",
                });
              }, 100);
            }}
          >
            <Plus className="h-4 w-4" />
            {tx("SCHEMA_STRUCTURE.ADD_PROPERTY")}
          </Button>
        </div>
      </div>
    );
  };

  // The table used to pick from five different `calc(100vh - N)` values
  // depending on mode and dirtiness, each one re-derived by hand whenever
  // anything above it changed height. The page is a flex column down to here
  // now, so the table just takes the room that is left.
  const useDivWrapper = disableFormElement || isEmbedded;
  const FormWrapper = useDivWrapper ? "div" : "form";
  const wrapperClass = isEmbedded
    ? "space-y-3"
    : "flex min-h-0 flex-1 flex-col space-y-3";
  const formProps = useDivWrapper
    ? { className: wrapperClass }
    : { onSubmit: handleSubmit(onSubmit), className: wrapperClass };

  return schemaDetails?.id ? (
    <>
      <FormWrapper {...formProps}>
        <Card
          className={cn(
            "flex flex-col overflow-hidden shadow-none",
            isEmbedded ? "min-w-0" : "min-h-0 flex-1 rounded-t-none border-t-0",
          )}
        >
          {!isEmbedded && (
            <SchemaStructureHeader
              isEditMode={isEditMode}
              hasSelectedRows={bulkOperations.hasSelectedRows}
              selectedFieldEntriesLength={
                bulkOperations.selectedFieldEntries.length
              }
              fieldsLength={fields.length}
              schemaType={schemaType}
              activeTab={activeTab}
              onTabChange={setActiveTab}
              onEditToggle={handleEditToggle}
              onBulkDuplicate={bulkOperations.handleBulkDuplicate}
              onBulkDelete={bulkOperations.handleBulkDelete}
              onSelectAll={handleSelectAll}
              setIsPreviewDrawerOpen={setIsPreviewDrawerOpen}
              onExpandAll={treeTargets.some((t) => !t.blockedReason) ? () => setTreeExpansion(EVERYTHING_EXPANDED) : undefined}
              onCollapseAll={treeTargets.some((t) => !t.blockedReason) ? () => setTreeExpansion(NOTHING_EXPANDED) : undefined}
            />
          )}

          {/* Data Tab */}
          {activeTab === "data" && (
            <div className="mt-4 min-h-0 flex-1 overflow-hidden px-0">
              <SchemaDataTab
                schemaName={schemaDetails.schemaName}
                fields={templateFields}
                previewData={previewData}
                rawIntrospection={rawIntrospection}
                // Pending = no data yet and a fetch running. Written without `&&` so this
                // component's cognitive complexity stays as it is.
                introspectionPending={[isGatewayIntrospectionPending, isGatewayIntrospectionFetching].every(Boolean)}
                isLive={schemaDetails.isLive}
                piiFieldNames={savedPiiFieldNames}
                hasUnpublishedChanges={pendingSchemaIds.has(schemaDetails.id)}
                referenceFieldPaths={savedReferenceFieldPaths}
              />
            </div>
          )}

          {/* Indexes Tab */}
          {activeTab === "indexes" && (
            <div className="mt-4 min-h-0 flex-1 overflow-auto px-0">
              <SchemaIndexesTab
                schemaDefinitionItemId={schemaDetails.id}
                schemaType={schemaType}
                fields={schemaDetails.fields}
              />
            </div>
          )}

          {/* Desktop Table View */}
          <div
            className={cn(
              activeTab === "attribute" ? "hidden min-h-0 flex-1 xl:flex" : "hidden",
              "flex-col",
            )}
          >
            <SchemaTableScrollRegion embedded={isEmbedded}>
              {!(showEmptyState && isEmbedded) && (
                <Table
                  // Edit mode's fixed-width columns leave Description whatever is left;
                  // below this the table scrolls sideways rather than squashing it.
                  className={cn("w-full table-fixed", isEditMode && "min-w-[1040px]")}
                  // `overflow-x: auto` forces overflow-y to compute to `auto` too, which made
                  // this wrapper the sticky header's scroll container — and it never scrolls
                  // vertically. Stay `visible` so the header sticks to the real scroll region
                  // (which also scrolls sideways when the table is wider than the panel).
                  wrapperClassName="overflow-visible"
                >
                  {hasDesktopColumns && (
                    <colgroup>
                      {desktopColumnWidths.map((width, index) => (
                        <col key={`desktop-col-${index}`} style={{ width }} />
                      ))}
                    </colgroup>
                  )}
                  {hasDesktopColumns && (
                    <TableHeader className="sticky top-0 z-10 bg-card">
                      <TableRow>
                        {isEditMode && (
                          <TableHead>
                            {totalFieldLength > 0 && (
                              <Checkbox
                                checked={
                                  bulkOperations.hasSelectedRows &&
                                  bulkOperations.selectedFieldEntries.length ===
                                    fields.length
                                }
                                onCheckedChange={handleSelectAll}
                                aria-label={tx("SCHEMA_STRUCTURE.SELECT_ALL_PROPERTIES")}
                              />
                            )}
                          </TableHead>
                        )}
                        <TableHead>{tx("SCHEMA_STRUCTURE.PROPERTY")}</TableHead>
                        <TableHead>{tx("common:TYPE")}</TableHead>
                        <TableHead>{tx("SCHEMA_STRUCTURE.REQUIRED")}</TableHead>
                        <TableHead>{tx("SCHEMA_STRUCTURE.FLAGS")}</TableHead>
                        <TableHead
                          className={cn("text-left", !isEditMode && "px-3 md:px-3")}
                        >
                          {tx("common:DESCRIPTION")}
                        </TableHead>
                        {showRulesColumn && <TableHead>{tx("SCHEMA_STRUCTURE.RULES")}</TableHead>}
                        {isEditMode && <TableHead></TableHead>}
                      </TableRow>
                    </TableHeader>
                  )}
                  <TableBody ref={addPropertyScroll}>
                    {fields.map((field, index) => {
                       
                      const name = watch(`properties.${index}.name`);
                      const currentType = watch(`properties.${index}.type`);
                      const childSchema = findChildSchemaByType(
                        schemaItems,
                        currentType,
                      );
                      const originalField = schemaDetails.fields?.find(
                        (f) => f.name === name,
                      );
                      const isReadOnly =
                        schemaDetails?.schemaType === 1 &&
                        readonlyPropertyNames.includes(name);
                      const isNewField = index >= schemaDetails.fields.length;
                      const treeTarget = treeTargets.find((t) => t.field.name === name);
                      const isExpanded =
                        !isEditMode && Boolean(treeTarget) && !treeTarget?.blockedReason && isPathExpanded(treeExpansion, name);
                      return (
                        <Fragment key={field.id}>
                          <SchemaDesktopRow
                            key={field.id}
                            field={field}
                            index={index}
                            isEditMode={isEditMode}
                            isReadOnly={isReadOnly}
                            isNewField={isNewField}
                            activeRule={name ? activeRuleFor(name) : null}
                            selectedRows={bulkOperations.selectedRows}
                            onRowSelect={(fieldId, selected) =>
                              bulkOperations.setSelectedRows((prev) => ({
                                ...prev,
                                [fieldId]: selected,
                              }))
                            }
                            register={register}
                            watch={watch}
                            setValue={setValue}
                            errors={errors}
                            properties={properties}
                            onDuplicate={(idx) =>
                              insert(idx + 1, omitFieldArrayId(fields[idx]))
                            }
                            onDelete={remove}
                            schemaId={schemaDetails.id}
                            schemaName={schemaDetails.schemaName}
                            schemaType={schemaType}
                            schemaReadAccess={schemaDetails.readAccess}
                            schemaWriteAccess={schemaDetails.writeAccess}
                            schemaDeleteAccess={schemaDetails.deleteAccess}
                            openTypePopoverIndex={openTypePopoverIndex}
                            setOpenTypePopoverIndex={setOpenTypePopoverIndex}
                            schemaItems={schemaItems}
                            onTypeSearchChange={debouncedSetSearchText}
                            searchText={searchText}
                            onOpenAccessDrawer={(fieldTarget, title) => {
                              const qualified = fieldTarget?.name
                                ? buildValidationFieldName(resolvedAncestorPath, fieldTarget.name)
                                : "";
                              openAccessFor(
                                qualified,
                                fieldTarget,
                                fieldTarget?.name && resolvedAncestorPath.length > 0 ? tx("SCHEMA_STRUCTURE.ACCESS_FOR_QUALIFIED", { qualified }) : title,
                              );
                            }}
                            onOpenValidationDrawer={handleOpenValidationDrawer}
                            onOpenDefaultDrawer={handleOpenDefaultDrawer}
                            showDefaultButton={schemaType === 1 || isEmbedded}
                            isExpanded={isExpanded}
                            onToggleExpand={() => treeActions.onToggle(name)}
                            expandBlockedReason={treeTarget?.blockedReason ?? null}
                            childSchema={childSchema}
                            totalFieldsLength={totalFieldLength}
                            showAccessColumn={schemaType === 1 || isEmbedded}
                            showAccessValidationColumn={
                              !shouldHideAccessValidation
                            }
                            visibleColumnCount={visibleColumnCount}
                            originalFieldFromSchema={originalField}
                          />
                          {isExpanded &&
                            !isRowHidden(name) &&
                            (nestedRowsByRoot.get(name) ?? []).map((row) => (
                              <NestedTreeRowView
                                key={`${field.id}:${row.path}`}
                                row={row}
                                columnCount={visibleColumnCount}
                                showRules={showRulesColumn}
                                showAccess={schemaType === 1 || isEmbedded}
                                showDefault={schemaType === 1 || isEmbedded}
                                activeRule={row.kind === "field" ? activeRuleFor(row.path) : null}
                                actions={treeActions}
                              />
                            ))}
                        </Fragment>
                      );
                    })}
                    {showEmptyCustomPropertiesHeader && (
                      <TableRow className="hover:bg-transparent">
                        <TableCell
                          colSpan={visibleColumnCount}
                          className="bg-muted/30 px-4 py-2"
                        >
                          <div className="text-sm font-medium text-foreground">
                            {tx("SCHEMA_STRUCTURE.SCHEMANAME_PROPERTIES", { schemaName: schemaDetails.schemaName, customFieldsCount })}
                          </div>
                        </TableCell>
                      </TableRow>
                    )}
                  </TableBody>
                </Table>
              )}
              {showEmptyState && <EmptySchemaPropertyState />}
            </SchemaTableScrollRegion>
          </div>

          {/* Mobile Card View */}
          <div
            className={cn(
              activeTab === "attribute" ? "flex min-h-0 flex-1 xl:hidden" : "hidden",
              "flex-col",
            )}
          >
            <div className="min-h-0 flex-1 overflow-auto">
              <div className="min-w-0 space-y-3 pb-4">
                {fields.map((field, index) => {
                  const name = watch(`properties.${index}.name`);
                  const currentType = watch(`properties.${index}.type`);
                  const childSchema = findChildSchemaByType(
                    schemaItems,
                    currentType,
                  );
                  const originalField = schemaDetails.fields?.find(
                    (f) => f.name === name,
                  );
                  const isReadOnly =
                    schemaDetails?.schemaType === 1 &&
                    readonlyPropertyNames.includes(name);
                  const isNewField = index >= schemaDetails.fields.length;
                  const isExpanded = expandedRowIndex === index;
                  return (
                    <Fragment key={field.id}>
                      <SchemaMobileCard
                        field={field}
                        index={index}
                        isEditMode={isEditMode}
                        isReadOnly={isReadOnly}
                        isNewField={isNewField}
                        selectedRows={bulkOperations.selectedRows}
                        onRowSelect={(fieldId, selected) =>
                          bulkOperations.setSelectedRows((prev) => ({
                            ...prev,
                            [fieldId]: selected,
                          }))
                        }
                        register={register}
                        watch={watch}
                        setValue={setValue}
                        errors={errors}
                        properties={properties}
                        onDuplicate={(idx) =>
                          insert(idx + 1, omitFieldArrayId(fields[idx]))
                        }
                        onDelete={remove}
                        schemaId={schemaDetails.id}
                        schemaName={schemaDetails.schemaName}
                        schemaType={schemaType}
                        schemaReadAccess={schemaDetails.readAccess}
                        schemaWriteAccess={schemaDetails.writeAccess}
                        schemaDeleteAccess={schemaDetails.deleteAccess}
                        openMobileTypePopoverIndex={openMobileTypePopoverIndex}
                        setOpenMobileTypePopoverIndex={
                          setOpenMobileTypePopoverIndex
                        }
                        schemaItems={schemaItems}
                        onTypeSearchChange={debouncedSetSearchText}
                        searchText={searchText}
                        onOpenAccessDrawer={(fieldTarget, title) => {
                          setCurrentAccessFieldTarget(fieldTarget ?? null);
                          const nestedTitle =
                            fieldTarget?.name && resolvedAncestorPath.length > 0
                              ? tx("SCHEMA_STRUCTURE.ACCESS_FOR_BUILDVALIDATIONFIELDNAME", { buildValidationFieldName: buildValidationFieldName(resolvedAncestorPath, fieldTarget.name) })
                              : title;
                          setCurrentAccessDrawerTitle(nestedTitle);
                          setIsPropertyAccessDrawerOpen(true);
                        }}
                        onOpenValidationDrawer={handleOpenValidationDrawer}
                        onOpenDefaultDrawer={handleOpenDefaultDrawer}
                        showDefaultButton={schemaType === 1 || isEmbedded}
                        isExpanded={isExpanded}
                        onToggleExpand={handleToggleExpand}
                        childSchema={childSchema}
                        showAccessColumn={schemaType === 1 || isEmbedded}
                        showAccessValidationColumn={!shouldHideAccessValidation}
                        originalFieldFromSchema={originalField}
                        isNestedAttributePanel={isEmbedded}
                      />
                      {isExpanded && childSchema && (
                        <div className="mt-3">
                          <ChildSchemaExpandableContent
                            schemaId={childSchema.id}
                            projectKey={projectKey}
                            rootSchemaId={resolvedRootSchemaId}
                            ancestorPath={[...resolvedAncestorPath, name]}
                            parentSchemaId={schemaDetails.id}
                            parentPropertyName={name}
                            parentFieldWithNested={originalField}
                            hideAccessValidation={shouldHideAccessValidation}
                            policyEntitySchemaName={
                              policyEntitySchemaName ?? schemaDetails.schemaName
                            }
                            onOpenStandaloneSchemaEditor={
                              onOpenStandaloneSchemaEditor
                            }
                          />
                        </div>
                      )}
                    </Fragment>
                  );
                })}
                {emptyStateMobile && (
                  <>
                    <div className="rounded-lg bg-muted/30 px-4 py-3">
                      <div className="text-sm font-medium text-foreground">
                        {tx("SCHEMA_STRUCTURE.SCHEMANAME_PROPERTIES", { schemaName: schemaDetails.schemaName, customFieldsCount })}
                      </div>
                    </div>
                    <EmptySchemaPropertyState />
                  </>
                )}
              </div>
            </div>
          </div>

          {/* Bottom Add Property */}
          {isEditMode && activeTab === "attribute" && !isEmbedded && (
            <div className="mt-4">
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  append({ ...defaultProperty });
                  setTimeout(() => {
                    addPropertyScroll.current?.scrollIntoView({
                      behavior: "smooth",
                      block: "end",
                      inline: "nearest",
                    });
                  }, 100);
                }}
              >
                {tx("SCHEMA_STRUCTURE.ADD_PROPERTY_2")}
              </Button>
            </div>
          )}
          {activeTab === "attribute" && isEditMode && isDirty && !isEmbedded && (
            <SchemaDirtyBar
              isValid={isValid}
              isEmpty={fields.length === 0}
              isSaving={isSaving}
              diff={schemaDiff}
              onSave={useDivWrapper ? () => handleSubmit(onSubmit)() : undefined}
            />
          )}
        </Card>
      </FormWrapper>

      <Dialog
        open={isEditConfirmationModalOpen}
        onOpenChange={setIsEditConfirmationModalOpen}
      >
        <ConfirmationModal
          onCancel={() => {}}
          onConfirm={handleSchemaSave}
          data={{
            dialogTitle: saveChangesTitle(schemaDiff.count, tx),
            // The old text said updates "impact all existing data" without
            // naming a field, so it read the same whether you fixed a
            // description or dropped a column.
            dialogSubtitle: <SchemaChangeReview diff={schemaDiff} />,
            confirmButton: tx("common:UPDATE"),
            cancelButton: tx("common:CANCEL"),
          }}
        />
      </Dialog>

      {bulkOperations.bulkAccessTargets && (
        <SchemaAccessControlDrawer
          schemaId={resolvedRootSchemaId}
          schemaName={effectivePolicySchemaName}
          fields={schemaDetails.fields}
          level="column"
          readAccessLevel={schemaDetails.readAccessLevel}
          writeAccessLevel={schemaDetails.writeAccessLevel}
          editAccessLevel={schemaDetails.editAccessLevel}
          deleteAccessLevel={schemaDetails.deleteAccessLevel}
          fieldNames={bulkOperations.selectedFieldNames.map((fn) =>
            buildValidationFieldName(resolvedAncestorPath, fn),
          )}
          title={bulkOperations.bulkAccessTitle}
          open={bulkOperations.isBulkAccessDrawerOpen}
          onOpenChange={(open) => {
            bulkOperations.setIsBulkAccessDrawerOpen(open);
            if (!open) {
              bulkOperations.setBulkAccessTargets(null);
              bulkOperations.setBulkAccessTitle(tx("SCHEMA_STRUCTURE.MANAGE_ACCESS"));
              bulkOperations.setSelectedFieldNames([]);
            }
          }}
        />
      )}

      <SchemaAccessControlDrawer
        schemaId={resolvedRootSchemaId}
        schemaName={effectivePolicySchemaName}
        fields={schemaDetails.fields}
        level="column"
        readAccessLevel={schemaDetails.readAccessLevel}
        writeAccessLevel={schemaDetails.writeAccessLevel}
        editAccessLevel={schemaDetails.editAccessLevel}
        deleteAccessLevel={schemaDetails.deleteAccessLevel}
        fieldNames={
          currentAccessFieldTarget
            ? [
                buildValidationFieldName(
                  resolvedAncestorPath,
                  currentAccessFieldTarget.name,
                ),
              ]
            : []
        }
        title={currentAccessDrawerTitle}
        open={isPropertyAccessDrawerOpen}
        onOpenChange={(open) => {
          setIsPropertyAccessDrawerOpen(open);
          if (!open) {
            setCurrentAccessFieldTarget(null);
            setCurrentAccessDrawerTitle(tx("SCHEMA_STRUCTURE.MANAGE_ACCESS"));
          }
        }}
      />

      {currentValidationFieldName && (
        <SchemaFieldValidationDrawer
          key={`${resolvedRootSchemaId}:${currentValidationFieldName}`}
          fieldName={currentValidationFieldName}
          fieldType={currentValidationFieldMeta.fieldType}
          enumValues={currentValidationFieldMeta.enumValues}
          isArray={currentValidationFieldMeta.isArray}
          schemaId={resolvedRootSchemaId}
          projectKey={projectKey}
          schemaName={schemaDetails.schemaName}
          initialValidationData={currentValidationRule}
          open={isValidationDrawerOpen}
          onOpenChange={(open) => {
            setIsValidationDrawerOpen(open);
            if (!open) {
              setCurrentValidationFieldName(null);
              setCurrentValidationRule(null);
            }
          }}
        />
      )}

      {currentDefaultTarget && (
        <DefaultValueDrawer
          key={`${resolvedRootSchemaId}:${currentDefaultTarget.fieldName}`}
          fieldName={currentDefaultTarget.fieldName}
          fieldType={currentDefaultTarget.fieldType}
          isArray={currentDefaultTarget.isArray}
          enumValues={currentDefaultTarget.enumValues}
          schemaId={resolvedRootSchemaId}
          projectKey={projectKey}
          schemaName={schemaDetails.schemaName}
          initialDefault={currentDefaultTarget.defaultValue}
          open
          onOpenChange={(open) => {
            if (!open) setCurrentDefaultTarget(null);
          }}
        />
      )}

      {/* Mobile Preview Drawer - Controlled */}
      <SchemaPreviewDrawer
        schemaName={schemaDetails.schemaName}
        schemaType={schemaType}
        fields={templateFields}
        previewData={previewData}
        title={tx("SCHEMA_STRUCTURE.SCHEMANAME_PREVIEW", { schemaName: schemaDetails.schemaName })}
        open={isPreviewDrawerOpen}
        onOpenChange={setIsPreviewDrawerOpen}
        rawIntrospection={rawIntrospection}
        isGatewayIntrospectionPending={isGatewayIntrospectionPending}
        isGatewayIntrospectionFetching={isGatewayIntrospectionFetching}
        schemaDetails={schemaDetails}
        allSchemas={allSchemas}
        liveState={schemaLiveState(schemaDetails, pendingSchemaIds)}
      />
    </>
  ) : (
    <InfoCard
      title={tx("SCHEMA_STRUCTURE.SCHEMA_STRUCTURE")}
      message={tx("SCHEMA_STRUCTURE.SELECT_A_SCHEMA_FROM_THE_SIDEBAR")}
    />
  );
}
