"use client";

import { useT } from "@seliseblocks/genesis-os/i18n";
import { isSchemaNotFound, useSchemaDetails } from "@/modules/data/data-gateway/hooks/use-configuration";
import { IField, ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import {
  createEmptyAccessRuleSet,
  mergeFieldsWithParentData,
  normalizeAccessRuleSet,
  normalizeSchemaFields,
} from "@/modules/data/data-gateway/utils/schema-normalization";
import { OPERATION_ACCESS_SCHEMA, OPERATION_ACCESS_SCHEMA_ID } from "@/modules/data/data-gateway/utils/schema-structure.utils";
import SchemaStructureTable from "@/modules/data/data-gateway/components/schema-structure";

const createEmptySchemaDetails = (projectKey: string): ISchemaDetails => ({
  id: "",
  schemaName: "",
  schemaType: 0,
  collectionName: "",
  fields: [],
  totalPermissions: 0,
  totalRoles: 0,
  totalUsers: 0,
  readAccess: createEmptyAccessRuleSet(),
  writeAccess: createEmptyAccessRuleSet(),
  deleteAccess: createEmptyAccessRuleSet(),
  projectKey,
  isRlsEnabled: false,
  isClsEnabled: false,
  projectShortKey: "",
  totalSchemaReferences: 0,
  schemaReferences: [],
  readAccessLevel: 1,
  writeAccessLevel: 1,
  editAccessLevel: 1,
  deleteAccessLevel: 1,
});

/** Parent entity field shape when merging nested validation/access into a child schema table. */
export type ParentFieldWithNestedPayload = {
  fields?: Array<{
    name: string;
    type?: string;
    isArray?: boolean;
    isPIIData?: boolean;
    isUniqueData?: boolean;
    requiredOn?: IField["requiredOn"];
    description?: string;
    validationRule?: unknown;
    totalValidationRules?: number;
    readAccessLevel?: number;
    writeAccessLevel?: number;
    editAccessLevel?: number;
    deleteAccessLevel?: number;
    fields?: ParentFieldWithNestedPayload["fields"];
  }>;
};

interface ChildSchemaExpandableContentProps {
  schemaId: string;
  projectKey: string;
  /** Root schema ID for validation API (top-level schema being edited) */
  rootSchemaId?: string;
  /** Ancestor path for multi-level nesting (e.g. ["B", "C"] for A.B.C.password) */
  ancestorPath?: string[];
  /** Parent schema ID (for backward compat) */
  parentSchemaId?: string;
  /** Parent property name when nested (e.g. "Assignee") */
  parentPropertyName?: string;
  /** Parent field with nested fields from API (for validation display + access levels) */
  parentFieldWithNested?: ParentFieldWithNestedPayload;
  /** When true, the Access | Validation column is hidden (used when parent is Child tab) */
  hideAccessValidation?: boolean;
  /** Root entity schema name for policy APIs when this table is embedded under a parent */
  policyEntitySchemaName?: string;
  onOpenStandaloneSchemaEditor?: (schemaId: string) => void;
}

export function ChildSchemaExpandableContent({
  schemaId,
  projectKey,
  rootSchemaId,
  ancestorPath,
  parentSchemaId,
  parentPropertyName,
  parentFieldWithNested,
  hideAccessValidation,
  policyEntitySchemaName,
  onOpenStandaloneSchemaEditor,
}: ChildSchemaExpandableContentProps) {
  const { t } = useT("data.gateway.schema");
  // OperationAccess is a fixed platform shape, not a project schema: nothing to fetch.
  const isOperationAccess = schemaId === OPERATION_ACCESS_SCHEMA_ID;
  const {
    data: schemaDetailsQuery,
    isLoading,
    error,
  } = useSchemaDetails(schemaId, projectKey, { enabled: !isOperationAccess });
  const res = schemaDetailsQuery?.data;
  const fetched: ISchemaDetails | null = res
    ? {
        id: res.id,
        schemaName: res.schemaName,
        schemaType: res.schemaType,
        collectionName: res.collectionName,
        fields: normalizeSchemaFields(res.fields),
        totalPermissions: res.totalPermissions,
        totalUsers: res.totalUsers,
        totalRoles: res.totalRoles,
        readAccess: normalizeAccessRuleSet(res.readAccess),
        writeAccess: normalizeAccessRuleSet(res.writeAccess),
        deleteAccess: normalizeAccessRuleSet(res.deleteAccess),
        projectKey: res.projectKey ?? projectKey,
        isRlsEnabled: res.isRlsEnabled ?? false,
        isClsEnabled: res.isClsEnabled ?? false,
        projectShortKey: res.projectShortKey,
        totalSchemaReferences: res.totalSchemaReferences,
        schemaReferences: res.schemaReferences,
        readAccessLevel: res.readAccessLevel,
        writeAccessLevel: res.writeAccessLevel,
        editAccessLevel: res.editAccessLevel,
        deleteAccessLevel: res.deleteAccessLevel,
      }
    : null;
  const schemaDetails: ISchemaDetails = isOperationAccess
    ? { ...OPERATION_ACCESS_SCHEMA, projectKey }
    : (fetched ?? createEmptySchemaDetails(projectKey));

  const fieldsWithParentValidation = mergeFieldsWithParentData(
    schemaDetails.fields ?? [],
    parentFieldWithNested?.fields,
  );

  const resolvedAncestorPath = ancestorPath ?? (parentPropertyName ? [parentPropertyName] : []);

  // The child schema no longer exists: say so, rather than showing it as an empty table.
  if (!isOperationAccess && isSchemaNotFound(error)) {
    return (
      <div className="min-w-0 max-w-full bg-muted/20">
        <p className="py-3 text-sm text-muted-foreground">{t("CHILD_SCHEMA_EXPANDABLE_CONTENT.SCHEMA_UNAVAILABLE")}</p>
      </div>
    );
  }

  return (
    <div className="min-w-0 max-w-full bg-muted/20">
      <SchemaStructureTable
        {...schemaDetails}
        fields={fieldsWithParentValidation}
        isLoading={!isOperationAccess && isLoading}
        compactView
        rootSchemaId={rootSchemaId ?? parentSchemaId}
        ancestorPath={resolvedAncestorPath}
        // The server keeps Read.Roles-style entries for these lists, so they take access, rules and defaults like any nested property.
        hideAccessValidation={hideAccessValidation}
        policyEntitySchemaName={policyEntitySchemaName ?? schemaDetails.schemaName}
        onOpenStandaloneSchemaEditor={onOpenStandaloneSchemaEditor}
      />
    </div>
  );
}
