"use client";

import { lazy, Suspense, useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { Braces, List, RefreshCw, Table2, TriangleAlert } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/modules/data/components/ui-kits/alert/alert";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { useExecuteGraphQL } from "@/modules/data/data-gateway/hooks/use-configuration";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { HttpError } from "@/modules/data/lib/http";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import {
  buildResolvedSelectionLines,
  parseFieldDoesNotExistErrors,
  resolveDataTabSelection,
  withItemId,
  type DataTabField,
  type DataTabSelection,
  type FieldDoesNotExistError,
} from "@/modules/data/data-gateway/utils/data-tab-selection";
import {
  resolvePublishedRecordShape,
  type PublishedRecordShape,
} from "@/modules/data/data-gateway/utils/published-record-shape";
import { deleteRecord, recordPath } from "@/modules/data/data-gateway/rest/record-api";
import { gatewayBaseUrl } from "@/modules/data/data-gateway/rest/gateway-base";
import { checkGatewayPath } from "@/modules/data/data-gateway/rest/path-guard";
import {
  describeWriteFailure,
  type Translate,
} from "@/modules/data/data-gateway/components/schema-data/record-form";
import type {
  RowActions,
  RowWriteState,
} from "@/modules/data/data-gateway/components/schema-data/record-row-menu";
import { DeleteRecordDialog } from "@/modules/data/data-gateway/components/schema-data/delete-record-dialog";
import type { EditTarget } from "@/modules/data/data-gateway/components/schema-data/record-edit-drawer";
import { DataListView } from "@/modules/data/data-gateway/components/schema-data/data-list-view";
import { DataJsonView } from "@/modules/data/data-gateway/components/schema-data/data-json-view";
import { DataTableView } from "@/modules/data/data-gateway/components/schema-data/data-table-view";
import { FilterPopover } from "@/modules/data/data-gateway/components/schema-data/toolbar/filter-popover";
import { ProjectionPopover } from "@/modules/data/data-gateway/components/schema-data/toolbar/projection-popover";
import { SortPopover } from "@/modules/data/data-gateway/components/schema-data/toolbar/sort-popover";
import { ResetButton } from "@/modules/data/data-gateway/components/schema-data/toolbar/reset-button";
import { ExportDataButton } from "@/modules/data/data-gateway/components/schema-data/toolbar/export-data-button";
import { ImportDataButton } from "@/modules/data/data-gateway/components/schema-data/toolbar/import-data-button";
import { DataPagination } from "@/modules/data/data-gateway/components/schema-data/toolbar/data-pagination";
import {
  isBaseEntityAccessField,
  OPERATION_ACCESS_PREVIEW,
} from "@/modules/data/data-gateway/utils/schema-structure.utils";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";
import { useCan } from "@/lib/feature-access/feature-access-context";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

// The edit drawer and Monaco load only when a drawer first opens.
const RecordEditDrawer = lazy(
  () => import("@/modules/data/data-gateway/components/schema-data/record-edit-drawer"),
);

// The import modal, its checks, the upload and the import state load only when "Import data" is first clicked (P-c).
const DataImportPanel = lazy(
  () => import("@/modules/data/data-gateway/components/schema-data/import-data/import-data-modal"),
);

type ViewMode = "list" | "json" | "table";

const PAGE_SIZE_OPTIONS = [10, 50, 100, 200] as const;

/**
 * How long the first query waits for the gateway introspection. After that the
 * tab stops waiting and queries from the form fields, as it did before it waited
 * at all, so a hung introspection request never leaves it on the skeleton.
 */
export const INTROSPECTION_WAIT_MS = 15_000;

/** A double quote escaped for a GraphQL string literal. */
const ESCAPED_QUOTE = String.raw`\"`;

/** The gateway's query root name, used to read its errors when introspection is unavailable. */
const DEFAULT_QUERY_TYPE_NAME = "Query";

type TemplateField = DataTabField;

interface SchemaDataTabProps {
  schemaName: string;
  fields: TemplateField[];
  /** Used to build the selection only while the live gateway type is unknown. */
  previewData: Record<string, unknown>;
  /** The project's gateway introspection; undefined keeps the query built from the form. */
  rawIntrospection?: unknown;
  /** True while introspection has no data yet and a fetch is running. */
  introspectionPending?: boolean;
  /** The schema's live state: true, false (not in the live version) or null/absent (no live version known). */
  isLive?: boolean | null;
  /** Fields marked PII in the saved schema; the edit drawer never reads or shows their values. */
  piiFieldNames?: ReadonlySet<string>;
  /** The schema has saved but unpublished changes; the drawer then notes that it shows the published fields. */
  hasUnpublishedChanges?: boolean;
  /** Paths (`Field` or `Dto.Field`) of the saved fields with a Reference rule; the import sample leaves them out. */
  referenceFieldPaths?: ReadonlySet<string>;
}

const NO_PII: ReadonlySet<string> = new Set();
const NO_REFERENCES: ReadonlySet<string> = new Set();
const ITEM_ID = "ItemId";
const HIDDEN_ITEM_ID: ReadonlySet<string> = new Set([ITEM_ID]);

type TabError =
  | { kind: "message"; message: string }
  | { kind: "missing-fields"; fields: FieldDoesNotExistError[]; raw: string }
  | { kind: "not-live"; raw: string }
  /** The gateway answered the list query with GraphQL errors and no list data (#144). */
  | { kind: "rejected"; raw: string };

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function buildSelectionFields(
  fields: TemplateField[],
  previewData: Record<string, unknown>,
  indentLevel = 3,
): string[] {
  const indent = "  ".repeat(indentLevel);
  const lines: string[] = [];

  const formatNested = (obj: Record<string, unknown>, level: number): string[] => {
    const nestedIndent = "  ".repeat(level);
    const nestedLines: string[] = [];
    Object.keys(obj).forEach((key) => {
      const val = obj[key];
      if (Array.isArray(val) && val.length > 0 && typeof val[0] === "object" && val[0] !== null) {
        nestedLines.push(
          `${nestedIndent}${key} {`,
          ...formatNested(val[0] as Record<string, unknown>, level + 1),
          `${nestedIndent}}`,
        );
      } else if (typeof val === "object" && val !== null && !Array.isArray(val)) {
        nestedLines.push(
          `${nestedIndent}${key} {`,
          ...formatNested(val as Record<string, unknown>, level + 1),
          `${nestedIndent}}`,
        );
      } else {
        nestedLines.push(`${nestedIndent}${key}`);
      }
    });
    return nestedLines;
  };

  fields.forEach((field) => {
    if (field.name in previewData) {
      const fieldValue = previewData[field.name];

      if (Array.isArray(fieldValue) && fieldValue.length > 0) {
        const firstItem = fieldValue[0];
        if (typeof firstItem === "object" && firstItem !== null) {
          lines.push(
            `${indent}${field.name} {`,
            ...formatNested(firstItem as Record<string, unknown>, indentLevel + 1),
            `${indent}}`,
          );
          return;
        }
      }

      if (typeof fieldValue === "object" && fieldValue !== null && !Array.isArray(fieldValue)) {
        lines.push(
          `${indent}${field.name} {`,
          ...formatNested(fieldValue as Record<string, unknown>, indentLevel + 1),
          `${indent}}`,
        );
        return;
      }
    }

    lines.push(`${indent}${field.name}`);
  });

  return lines;
}

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/**
 * The preview with the built-in `{ Roles UserIds Permissions }` shape for the base entity's access fields
 * (Create/Read/Update/Delete typed OperationAccess) that have no object preview. The preview knows that shape
 * only from the project's child schemas, which may not have loaded or may not include it; a project's own
 * OperationAccess schema (an object preview) still wins, as on the gateway. The input is never mutated.
 */
function withAccessListShapes(
  fields: TemplateField[],
  previewData: Record<string, unknown>,
): Record<string, unknown> {
  let effective = previewData;
  fields.forEach((field) => {
    if (!isBaseEntityAccessField(field.name, field.type) || isPlainObject(previewData[field.name]))
      return;
    if (effective === previewData) effective = { ...previewData };
    effective[field.name] = OPERATION_ACCESS_PREVIEW;
  });
  return effective;
}

/** The selection built from the form fields and preview data, used while the live type is unknown. */
function buildFormSelectionLines(
  fields: TemplateField[],
  previewData: Record<string, unknown>,
  projectionFields?: string[],
): string[] {
  let selectedFields = fields;
  if (projectionFields && projectionFields.length > 0) {
    const filtered = fields.filter((f) => projectionFields.includes(f.name));
    if (filtered.length > 0) selectedFields = filtered;
  }
  return buildSelectionFields(selectedFields, withAccessListShapes(selectedFields, previewData));
}

/** The names a projection can pick from: the selectable fields when resolved, else the form fields. */
function availableNames(selection: DataTabSelection, fields: TemplateField[]): string[] {
  return (selection.status === "resolved" ? selection.selectable : fields).map(
    (field) => field.name,
  );
}

/** Every query selects `ItemId` when the projection would leave it out, so the row actions can address records. */
function buildSelectionLines(
  selection: DataTabSelection,
  fields: TemplateField[],
  previewData: Record<string, unknown>,
  projectionFields?: string[],
): string[] {
  const projection = withItemId(projectionFields, availableNames(selection, fields));
  return selection.status === "resolved"
    ? buildResolvedSelectionLines(selection, projection)
    : buildFormSelectionLines(fields, previewData, projection);
}

/** The row id as the REST path uses it, or null when the row has none. */
function rowItemId(row: Record<string, unknown>): string | null {
  const id = row[ITEM_ID];
  if (typeof id === "string" && id !== "") return id;
  if (typeof id === "number") return String(id);
  return null;
}

/**
 * Whether Edit and Delete can be used for every row with an `ItemId` (spec §4, write state table).
 *
 * `isLive` null or absent means the server can't tell, not that nothing is published: its live catalog reads the
 * published snapshot, and a tenant whose live version predates snapshots has none to read although the gateway
 * serves it (`TenantSchemaConfigurator` bootstraps it from the drafts). The published introspection, which the
 * gateway builds from what it serves (D11), then decides: entity on it -> writable; not on it -> nothing published.
 */
function tabWriteState(
  isLive: boolean | null | undefined,
  shape: PublishedRecordShape,
  selection: DataTabSelection,
  isWaitingForIntrospection: boolean,
  t: Translate,
): RowWriteState {
  const disabled = (key: string): RowWriteState => ({ edit: false, delete: false, reason: t(key) });
  if (isLive === false) return disabled("RECORD_ROW_MENU.NOT_LIVE");
  const isLiveKnown = isLive === true;
  if (shape.status === "not-on-gateway" || selection.status === "not-on-gateway") {
    return disabled(
      isLiveKnown ? "RECORD_ROW_MENU.NOT_ON_GATEWAY" : "RECORD_ROW_MENU.NOTHING_PUBLISHED",
    );
  }
  if (isWaitingForIntrospection) {
    // Without a known live state, Delete waits too: only the introspection can show the schema is published.
    return {
      edit: false,
      delete: isLiveKnown,
      reason: t("RECORD_ROW_MENU.LOADING_PUBLISHED_SCHEMA"),
    };
  }
  if (shape.status !== "ok") {
    return {
      edit: false,
      delete: isLiveKnown,
      reason: t("RECORD_ROW_MENU.PUBLISHED_SCHEMA_UNAVAILABLE"),
    };
  }
  return { edit: true, delete: true };
}

/** The not-live or missing-fields error when every gateway error is a "Field … does not exist on type …"; else null. */
function fieldErrorsToTabError(
  errors: unknown,
  raw: string,
  listFieldName: string,
  queryTypeName: string,
): TabError | null {
  const fieldErrors = parseFieldDoesNotExistErrors(errors);
  if (!fieldErrors) return null;
  const [first] = fieldErrors;
  const isListFieldMissing =
    fieldErrors.length === 1 && first.field === listFieldName && first.type === queryTypeName;
  return isListFieldMissing
    ? { kind: "not-live", raw }
    : { kind: "missing-fields", fields: fieldErrors, raw };
}

/** Maps a failed request to what the error state shows; 404 and unknown errors keep today's text. */
function toTabError(
  err: unknown,
  listFieldName: string,
  queryTypeName: string,
  translate: (key: string) => string,
): TabError {
  if (err instanceof HttpError) {
    if (err.status === 404) {
      return {
        kind: "message",
        message: translate("SCHEMA_DATA_TAB.PLEASE_CHECK_THE_SERVER_STATUS"),
      };
    }
    // The gateway's errors array; `HttpError.message` is its JSON text.
    const fieldError = fieldErrorsToTabError(err.errors, err.message, listFieldName, queryTypeName);
    if (fieldError) return fieldError;
  }
  return { kind: "message", message: err instanceof Error ? err.message : String(err) };
}

/**
 * The error for a 200 list response that carries GraphQL `errors` and no list data, or null to show the
 * response as today (rows, or the empty state). The details show the errors as JSON, like `HttpError.message`.
 */
function rejectedListToTabError(
  listData: unknown,
  errors: unknown,
  listFieldName: string,
  queryTypeName: string,
): TabError | null {
  if (listData != null || !Array.isArray(errors) || errors.length === 0) return null;
  const raw = JSON.stringify(errors);
  return (
    fieldErrorsToTabError(errors, raw, listFieldName, queryTypeName) ?? { kind: "rejected", raw }
  );
}

function safeResolveSelection(
  rawIntrospection: unknown,
  schemaName: string,
  fields: TemplateField[],
): DataTabSelection {
  try {
    return resolveDataTabSelection({ rawIntrospection, schemaName, fields });
  } catch (resolveError) {
    // The helper is written not to throw; if it ever does, keep the form-built query.
    console.error(resolveError);
    return { status: "unresolved" };
  }
}

function buildGetQuery(
  schemaName: string,
  selectionLines: string[],
  pageNo: number,
  pageSize: number,
  filter?: string,
  sortBy?: string,
  sortDescending?: boolean,
): string {
  const lines = [
    "query {",
    `  get${schemaName}s(`,
    "    input: {",
    `      pageNo: ${pageNo}`,
    `      pageSize: ${pageSize}`,
  ];

  if (filter?.trim()) {
    lines.push(`      filter: "${filter.replaceAll('"', ESCAPED_QUOTE)}"`);
  }
  if (sortBy) {
    const sortObj = JSON.stringify({ [sortBy]: sortDescending ? -1 : 1 });
    lines.push(`      sort: "${sortObj.replaceAll('"', ESCAPED_QUOTE)}"`);
  }

  lines.push(
    "    }",
    "  ) {",
    "    totalCount",
    "    items {",
    ...selectionLines,
    "    }",
    "  }",
    "}",
  );
  return lines.join("\n");
}

// ---------------------------------------------------------------------------
// Loading / Empty / Error states
// ---------------------------------------------------------------------------

function LoadingSkeleton() {
  return (
    <div className="space-y-3">
      {[1, 2, 3].map((i) => (
        <div key={i} className="space-y-2 rounded-lg border border-border p-4">
          <Skeleton className="h-4 w-16" />
          <Skeleton className="h-3 w-full" />
          <Skeleton className="h-3 w-3/4" />
          <Skeleton className="h-3 w-1/2" />
        </div>
      ))}
    </div>
  );
}

function EmptyState() {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  return (
    <div className="flex h-[calc(100vh-608px)] flex-col items-center justify-center text-center py-4">
      <p className="text-sm font-medium text-foreground">{t("common:NO_DATA")}</p>
      <p className="mt-1 text-xs text-muted-foreground">
        {t("SCHEMA_DATA_TAB.THIS_SCHEMA_HAS_NO_RECORDS_YET")}
      </p>
    </div>
  );
}

function FieldNameList({ names }: Readonly<{ names: string[] }>) {
  return (
    <ul className="flex flex-wrap gap-x-3 gap-y-1">
      {names.map((name) => (
        <li key={name} className="break-all font-mono">
          {name}
        </li>
      ))}
    </ul>
  );
}

/** Lists the form fields the live gateway type doesn't have; rows still render below it. */
function DriftNotice({ missingFields }: Readonly<{ missingFields: string[] }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  return (
    <Alert variant="warning" role="status" className="shrink-0 rounded-sm px-3 py-2.5 text-xs">
      <TriangleAlert aria-hidden="true" />
      <AlertTitle className="line-clamp-none font-semibold">
        {t("SCHEMA_DATA_TAB.SOME_FIELDS_AREN_T_IN_THE_LIVE")}
      </AlertTitle>
      <AlertDescription className="text-xs text-warning-800">
        <p>{t("SCHEMA_DATA_TAB.THEY_RE_LEFT_OUT_OF_THE")}</p>
        <FieldNameList names={missingFields} />
      </AlertDescription>
    </Alert>
  );
}

/** The raw gateway error, collapsed behind a toggle and rendered as text only. */
function ErrorDetails({ raw }: Readonly<{ raw: string }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [isOpen, setIsOpen] = useState(false);
  const detailsId = useId();
  return (
    <div className="mt-2 flex w-full flex-col items-center gap-1">
      <Button
        type="button"
        variant="link"
        className="h-auto p-0 text-xs"
        aria-expanded={isOpen}
        aria-controls={detailsId}
        onClick={() => setIsOpen((open) => !open)}
      >
        {isOpen ? t("SCHEMA_DATA_TAB.HIDE_DETAILS") : t("SCHEMA_DATA_TAB.SHOW_DETAILS")}
      </Button>
      <pre
        id={detailsId}
        hidden={!isOpen}
        className="w-full whitespace-pre-wrap break-all rounded-sm border border-border bg-muted p-2 text-left text-xs text-muted-foreground"
      >
        {raw}
      </pre>
    </div>
  );
}

function ErrorMessage({ error }: Readonly<{ error: TabError }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  if (error.kind === "message") {
    return <p className="mt-1 max-w-xs text-xs text-muted-foreground">{error.message}</p>;
  }
  if (error.kind === "not-live" || error.kind === "rejected") {
    return (
      <>
        <p className="mt-1 max-w-md text-xs text-muted-foreground">
          {error.kind === "not-live"
            ? t("SCHEMA_DATA_TAB.THIS_SCHEMA_ISN_T_IN_THE")
            : t("SCHEMA_DATA_TAB.THE_GATEWAY_COULDN_T_RUN_THE")}
        </p>
        <ErrorDetails raw={error.raw} />
      </>
    );
  }
  return (
    <>
      <div className="mt-1 flex max-w-md flex-col items-center gap-1 text-xs text-muted-foreground">
        <p>{t("SCHEMA_DATA_TAB.THE_LIVE_VERSION_DOESN_T_HAVE")}</p>
        <FieldNameList
          names={error.fields.map(({ field, type }) =>
            t("SCHEMA_DATA_TAB.FIELD_ON_TYPE", { field, type }),
          )}
        />
        <p>{t("SCHEMA_DATA_TAB.PUBLISH_THE_SCHEMA_THEN_REFRESH")}</p>
      </div>
      <ErrorDetails raw={error.raw} />
    </>
  );
}

function ErrorState({ error }: Readonly<{ error: TabError }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  return (
    <div className="flex flex-col items-center justify-center py-16 text-center">
      <p className="text-sm font-medium text-destructive">
        {t("SCHEMA_DATA_TAB.FAILED_TO_FETCH_DATA")}
      </p>
      <ErrorMessage error={error} />
    </div>
  );
}

const VIEW_TOGGLES: { mode: ViewMode; icon: ReactNode; label: string }[] = [
  {
    mode: "table",
    icon: <Table2 className="h-4 w-4" />,
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DATA_TAB.TABLE_VIEW");
    },
  },
  {
    mode: "json",
    icon: <Braces className="h-4 w-4" />,
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DATA_TAB.JSON_VIEW");
    },
  },
  {
    mode: "list",
    icon: <List className="h-4 w-4" />,
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_DATA_TAB.LIST_VIEW");
    },
  },
];

/** Import's reason to be off: the Delete action's reason, else a running import of this tab; none when it is on. */
function importDisabledReasonOf(
  writeState: RowWriteState,
  isImportRunning: boolean,
  t: Translate,
): string | undefined {
  if (!writeState.delete) return writeState.reason;
  return isImportRunning ? t("DATA_IMPORT.IMPORT_RUNNING") : undefined;
}

// ---------------------------------------------------------------------------
// SchemaDataTab
// ---------------------------------------------------------------------------

export function SchemaDataTab({
  schemaName,
  fields,
  previewData,
  rawIntrospection,
  introspectionPending = false,
  isLive,
  piiFieldNames = NO_PII,
  hasUnpublishedChanges = false,
  referenceFieldPaths = NO_REFERENCES,
}: Readonly<SchemaDataTabProps>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [viewMode, setViewMode] = useState<ViewMode>("table");
  const [data, setData] = useState<Record<string, unknown>[] | null>(null);
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<TabError | null>(null);
  const [pageNo, setPageNo] = useState(1);
  const [pageSize, setPageSize] = useState<number>(PAGE_SIZE_OPTIONS[0]);
  const [totalCount, setTotalCount] = useState(0);

  const fieldNames = fields.map((f) => f.name);
  const piiFields = useMemo(
    () => new Set(fields.filter((f) => f.isPIIData).map((f) => f.name)),
    [fields],
  );

  const [appliedQueryFilter, setAppliedQueryFilter] = useState("");
  const [appliedProjectionFields, setAppliedProjectionFields] = useState<string[]>([]);
  const [appliedSortField, setAppliedSortField] = useState("");
  const [appliedSortDirection, setAppliedSortDirection] = useState<"asc" | "desc">("asc");

  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));

  const { mutateAsync: executeGraphQL } = useExecuteGraphQL();
  const selectedProject = useProjectStore().selectedProject;
  const projectShortKey = selectedProject?.tenantSlug || "";

  // Which form fields the live gateway type has. Only the emitted selection text
  // (the key) decides whether a new query is needed, never object identity.
  const selection = useMemo(
    () => safeResolveSelection(rawIntrospection, schemaName, fields),
    [rawIntrospection, schemaName, fields],
  );
  const selectionKey = useMemo(
    () => buildSelectionLines(selection, fields, previewData).join("\n"),
    [selection, fields, previewData],
  );
  const queryTypeName =
    selection.status === "unresolved" ? DEFAULT_QUERY_TYPE_NAME : selection.queryTypeName;

  // The first query waits for introspection, at most INTROSPECTION_WAIT_MS per schema.
  const [waitExpiredFor, setWaitExpiredFor] = useState<string | null>(null);
  const isWaitingForIntrospection = introspectionPending && waitExpiredFor !== schemaName;

  useEffect(() => {
    if (!isWaitingForIntrospection) return;
    const timer = setTimeout(() => setWaitExpiredFor(schemaName), INTROSPECTION_WAIT_MS);
    return () => clearTimeout(timer);
  }, [isWaitingForIntrospection, schemaName]);

  // Only the newest request for the current schema may update the tab, and
  // nothing updates it after unmount.
  const requestSeqRef = useRef(0);
  const isMountedRef = useRef(false);
  const currentSchemaRef = useRef(schemaName);
  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
    };
  }, []);
  useEffect(() => {
    currentSchemaRef.current = schemaName;
  }, [schemaName]);

  // The published record shape for the edit drawer, read once per introspection and schema.
  const publishedShape = useMemo(
    () => resolvePublishedRecordShape(rawIntrospection, schemaName),
    [rawIntrospection, schemaName],
  );
  // The drawer never masks less than the list: the saved PII flags plus what the tab already masks.
  const drawerPii = useMemo(
    () => new Set([...piiFieldNames, ...piiFields]),
    [piiFieldNames, piiFields],
  );

  // The last automatic query: which schema, selection and selection status it used.
  const lastAutoQueryRef = useRef<{
    schemaName: string;
    selectionKey: string;
    status: DataTabSelection["status"];
  } | null>(null);

  const fetchData = async (
    page = pageNo,
    size = pageSize,
    filter = appliedQueryFilter,
    projectionFields = appliedProjectionFields,
    sortBy = appliedSortField,
    sortDescending = appliedSortDirection === "desc",
  ) => {
    if (!schemaName) return;
    setIsLoading(true);
    setError(null);
    // While the schema's first query waits for introspection, the change is kept
    // in state and goes out with that query.
    if (isWaitingForIntrospection && lastAutoQueryRef.current?.schemaName !== schemaName) return;
    await runQuery(page, size, filter, projectionFields, sortBy, sortDescending);
  };

  /** The request half of fetchData; callers set the loading/error flags first. */
  const runQuery = async (
    page: number,
    size: number,
    filter: string,
    projectionFields: string[],
    sortBy: string,
    sortDescending: boolean,
  ) => {
    if (!schemaName) return;
    requestSeqRef.current += 1;
    const requestSeq = requestSeqRef.current;
    const isCurrent = () =>
      isMountedRef.current &&
      requestSeq === requestSeqRef.current &&
      currentSchemaRef.current === schemaName;
    try {
      const query = buildGetQuery(
        schemaName,
        buildSelectionLines(
          selection,
          fields,
          previewData,
          projectionFields.length ? projectionFields : undefined,
        ),
        page,
        size,
        filter || undefined,
        sortBy || undefined,
        sortBy ? sortDescending : undefined,
      );
      const response = await executeGraphQL({ projectShortKey, query });
      if (!isCurrent()) return;

      const queryKey = `get${schemaName}s`;
      const body = response as Record<string, unknown> | null;
      const responseData = body?.data as Record<string, unknown> | null | undefined;
      const queryResult = responseData?.[queryKey] as Record<string, unknown> | null | undefined;
      // A 200 can still reject the query: GraphQL `errors` and no list data is an error, not an empty list.
      const rejected = rejectedListToTabError(queryResult, body?.errors, queryKey, queryTypeName);
      if (rejected) {
        setError(rejected);
        return;
      }
      const items = queryResult?.items;
      const count = (queryResult?.totalCount as number) ?? 0;

      setData(Array.isArray(items) ? (items as Record<string, unknown>[]) : []);
      setTotalCount(count);
    } catch (err) {
      if (isCurrent()) setError(toTabError(err, `get${schemaName}s`, queryTypeName, t));
    } finally {
      if (isCurrent()) setIsLoading(false);
    }
  };

  // Row actions: the record in the edit drawer or delete dialog. Each keeps its entity, so a schema switch
  // can never send a write to another entity; the reset below also closes them.
  const [editTarget, setEditTarget] = useState<EditTarget | null>(null);
  const [isDrawerLoaded, setIsDrawerLoaded] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState<{ entity: string; itemId: string } | null>(null);
  const [isDeleting, setIsDeleting] = useState(false);
  const focusReturnRef = useRef<{ trigger: HTMLElement | null; itemId: string } | null>(null);
  const pendingFocusRef = useRef<string | null>(null);
  const contentRef = useRef<HTMLDivElement>(null);

  // Reset the applied query on schema change (during render, so the new schema never renders
  // with the old filters), then fetch its first page.
  const [prevSchemaName, setPrevSchemaName] = useState<typeof schemaName | null>(null);
  if (schemaName !== prevSchemaName) {
    setPrevSchemaName(schemaName);
    setPageNo(1);
    setAppliedQueryFilter("");
    setAppliedProjectionFields([]);
    setAppliedSortField("");
    setAppliedSortDirection("asc");
    setWaitExpiredFor(null);
    setEditTarget(null);
    setDeleteTarget(null);
    if (schemaName) {
      setIsLoading(true);
      setError(null);
    }
  }

  // Automatic queries: the schema's first page once introspection has settled (or
  // the wait expired), then one re-query when introspection changes the computed
  // selection, for example after a publish re-seeds it. A schema that just became
  // live re-queries even when its selection text is the same. While introspection
  // stays unavailable, the form-built selection never re-queries on its own, as
  // before. User actions query on their own; equal re-renders query nothing.
  const selectionStatus = selection.status;
  useEffect(() => {
    const last = lastAutoQueryRef.current;
    const isFirstForSchema = last?.schemaName !== schemaName;
    if (!schemaName || (isWaitingForIntrospection && isFirstForSchema)) return;
    lastAutoQueryRef.current = { schemaName, selectionKey, status: selectionStatus };
    const sortDescending = appliedSortDirection === "desc";
    if (isFirstForSchema) {
      // The schema-change reset above already shows the skeleton.
      void runQuery(
        pageNo,
        pageSize,
        appliedQueryFilter,
        appliedProjectionFields,
        appliedSortField,
        sortDescending,
      );
      return;
    }
    const becameLive = last.status === "not-on-gateway" && selectionStatus === "resolved";
    const introspectionChangedSelection =
      last.selectionKey !== selectionKey &&
      (last.status !== "unresolved" || selectionStatus !== "unresolved");
    if (becameLive || introspectionChangedSelection) {
      void fetchData(
        pageNo,
        pageSize,
        appliedQueryFilter,
        appliedProjectionFields,
        appliedSortField,
        sortDescending,
      );
    }
    // Only these decide when an automatic query goes out; the paging, filter,
    // projection and sort it carries are read as they are at that moment.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schemaName, isWaitingForIntrospection, selectionKey, selectionStatus]);

  const handlePageChange = (nextPage: number) => {
    setPageNo(nextPage);
    fetchData(nextPage, pageSize);
  };

  const handlePageSizeChange = (value: string) => {
    const newSize = Number(value);
    setPageSize(newSize);
    setPageNo(1);
    fetchData(1, newSize);
  };

  const handleApplyProjection = (fields: string[]) => {
    setAppliedProjectionFields(fields);
    setPageNo(1);
    fetchData(
      1,
      pageSize,
      appliedQueryFilter,
      fields,
      appliedSortField,
      appliedSortDirection === "desc",
    );
  };

  const handleApplySort = (field: string, direction: "asc" | "desc") => {
    setAppliedSortField(field);
    setAppliedSortDirection(direction);
    setPageNo(1);
    fetchData(
      1,
      pageSize,
      appliedQueryFilter,
      appliedProjectionFields,
      field || undefined,
      direction === "desc",
    );
  };

  const handleResetAll = () => {
    setAppliedQueryFilter("");
    setAppliedProjectionFields([]);
    setAppliedSortField("");
    setAppliedSortDirection("asc");
    setPageNo(1);
    fetchData(1, pageSize, "", [], "", false);
  };

  // ---- Row actions: edit drawer and delete dialog ------------------------------------------

  // Writes finish after the click that started them; they refetch with the tab's state as it is then.
  const fetchDataRef = useRef(fetchData);
  useEffect(() => {
    fetchDataRef.current = fetchData;
  });
  const refetchCurrentPage = (page?: number) => {
    if (isMountedRef.current) fetchDataRef.current(page);
  };

  const writeState = tabWriteState(isLive, publishedShape, selection, isWaitingForIntrospection, t);

  // ---- Data import (#386) ----------------------------------------------------------------------

  const [isImportLoaded, setIsImportLoaded] = useState(false);
  const [isImportOpen, setIsImportOpen] = useState(false);
  // Importing records needs `data-gateway::change-records` (SPEC37 Appendix B).
  const canChangeRecords = useCan()("data-gateway", "change-records");
  const [isImportRunning, setIsImportRunning] = useState(false);
  const importButtonRef = useRef<HTMLButtonElement>(null);
  // Import follows the Delete action's state (Edit's not-live reasons; enabled for a live schema while the
  // introspection loads, D15), and waits while an import of this tab runs (C12).
  const importDisabledReason = importDisabledReasonOf(writeState, isImportRunning, t);
  const openImport = () => {
    setIsImportLoaded(true);
    setIsImportOpen(true);
  };

  /** The row's id when a request may use it; otherwise a toast, and null. */
  const usableItemId = (row: Record<string, unknown>): string | null => {
    const id = rowItemId(row);
    if (id === null) return null;
    const path = recordPath(schemaName, id);
    if (path === null || !checkGatewayPath(path, gatewayBaseUrl()).ok) {
      showErrorToast({
        title: t("RECORD_ACTIONS.ACTION_FAILED"),
        errors: [t("RECORD_ACTIONS.ID_CANT_BE_USED")],
      });
      return null;
    }
    return id;
  };

  const rowActions: RowActions = {
    getState: (row) =>
      rowItemId(row) === null
        ? { edit: false, delete: false, reason: t("RECORD_ROW_MENU.NO_ITEM_ID") }
        : writeState,
    onEdit: (row, _index, trigger) => {
      const id = usableItemId(row);
      if (id === null || publishedShape.status !== "ok") return;
      focusReturnRef.current = { trigger, itemId: id };
      setIsDrawerLoaded(true);
      // The drawer keeps the shape it opened with, even if the introspection changes while it is open.
      setEditTarget({ entity: schemaName, itemId: id, shape: publishedShape });
    },
    onDelete: (row, _index, trigger) => {
      const id = usableItemId(row);
      if (id === null) return;
      focusReturnRef.current = { trigger, itemId: id };
      setDeleteTarget({ entity: schemaName, itemId: id });
    },
  };

  /** Focuses the "⋯" of the row with this id; false when no such row is on screen. */
  const focusRowMenu = (itemId: string): boolean => {
    const triggers =
      contentRef.current?.querySelectorAll<HTMLElement>("[data-row-menu-item-id]") ?? [];
    const match = Array.from(triggers).find((el) => el.dataset.rowMenuItemId === itemId);
    match?.focus();
    return match !== undefined;
  };

  /**
   * Focus goes back to the row's "⋯", or to the list when the row is gone (spec §4, accessibility). After a write the
   * list reloads, so the row's new "⋯" is focused once the refetch has settled.
   */
  const restoreFocus = (event: Event) => {
    event.preventDefault();
    document.body.style.pointerEvents = "";
    const target = focusReturnRef.current;
    if (!target) return;
    if (target.trigger?.isConnected) target.trigger.focus();
    else if (isLoading) pendingFocusRef.current = target.itemId;
    else if (!focusRowMenu(target.itemId)) contentRef.current?.focus();
  };

  useEffect(() => {
    const itemId = pendingFocusRef.current;
    if (isLoading || itemId === null) return;
    pendingFocusRef.current = null;
    if (!focusRowMenu(itemId)) contentRef.current?.focus();
    // Runs when a refetch settles (isLoading off, new rows); focusRowMenu reads the DOM as it is then.
  }, [isLoading, data]);

  const confirmDelete = async () => {
    if (!deleteTarget || isDeleting) return;
    // The page to show afterwards: the previous one when this was the only row of a later page.
    const nextPage = data?.length === 1 && pageNo > 1 ? pageNo - 1 : pageNo;
    setIsDeleting(true);
    const result = await deleteRecord(deleteTarget.entity, deleteTarget.itemId);
    if (!isMountedRef.current) return;
    setIsDeleting(false);
    if (result.ok) {
      showSuccessToast({ description: t("DELETE_RECORD_DIALOG.RECORD_DELETED") });
      setDeleteTarget(null);
      if (nextPage !== pageNo) setPageNo(nextPage);
      refetchCurrentPage(nextPage);
      return;
    }
    const outcome = describeWriteFailure(result, [], t);
    if (outcome.toast.length > 0) {
      showErrorToast({ title: t("DELETE_RECORD_DIALOG.DELETE_FAILED"), errors: outcome.toast });
    }
    if (outcome.close) setDeleteTarget(null);
    if (outcome.refetch) refetchCurrentPage();
  };

  const isAnyFilterActive = !!(
    appliedQueryFilter ||
    appliedProjectionFields.length > 0 ||
    appliedSortField
  );

  const missingFields =
    selection.status === "resolved" && !isWaitingForIntrospection && !error
      ? selection.missingFields
      : [];

  // `ItemId` is selected for the row actions even when the projection leaves it out; it stays hidden then.
  const effectiveProjection = withItemId(
    appliedProjectionFields,
    availableNames(selection, fields),
  );
  const hiddenColumns =
    effectiveProjection === appliedProjectionFields ? undefined : HIDDEN_ITEM_ID;

  const showContent = !isLoading && !error && data !== null;
  const hasData = showContent && data.length > 0;
  const showPagination = !isLoading && !error && data !== null && totalCount > 0;

  return (
    <div className="flex h-full flex-col gap-2 overflow-hidden">
      {/* Toolbar */}
      <div className="flex items-center gap-4">
        {/* Left group: filter + project + sort + reset */}
        <div className="flex items-center gap-1">
          <FilterPopover
            fields={fields}
            appliedFilter={appliedQueryFilter}
            onApply={(filter) => {
              setAppliedQueryFilter(filter);
              setPageNo(1);
              fetchData(
                1,
                pageSize,
                filter,
                appliedProjectionFields,
                appliedSortField,
                appliedSortDirection === "desc",
              );
            }}
          />
          <ProjectionPopover
            fieldNames={fieldNames}
            appliedFields={appliedProjectionFields}
            onApply={handleApplyProjection}
          />
          <SortPopover
            fieldNames={fieldNames}
            appliedSortField={appliedSortField}
            appliedSortDirection={appliedSortDirection}
            onApply={handleApplySort}
            onClear={handleResetAll}
          />
          <ResetButton isActive={isAnyFilterActive} onReset={handleResetAll} />
        </div>

        {/* Spacer */}
        <div className="flex-1" />

        {/* Right group: export data + refresh + view toggles */}
        <div className="flex items-center gap-1">
          <ExportDataButton schemaName={schemaName} disabled={!showPagination} />
          {canChangeRecords && (
            <ImportDataButton
              disabledReason={importDisabledReason}
              onClick={openImport}
              buttonRef={importButtonRef}
            />
          )}
          <Button
            size="icon"
            variant="ghost"
            className="h-8 w-8"
            onClick={() => fetchData(pageNo)}
            disabled={isLoading}
            title={t("SCHEMA_DATA_TAB.REFRESH_DATA")}
          >
            <RefreshCw className={`h-4 w-4 ${isLoading ? "animate-spin" : ""}`} />
          </Button>

          <div className="flex items-center rounded-md border border-border bg-muted p-0.5">
            {VIEW_TOGGLES.map(({ mode, icon, label }) => (
              <button
                key={mode}
                type="button"
                title={label}
                aria-label={label}
                onClick={() => setViewMode(mode)}
                className={`flex h-7 w-7 items-center justify-center rounded transition-colors ${
                  viewMode === mode
                    ? "bg-background text-foreground shadow-xs"
                    : "text-muted-foreground hover:text-foreground"
                }`}
              >
                {icon}
              </button>
            ))}
          </div>
        </div>
      </div>

      {missingFields.length > 0 && <DriftNotice missingFields={missingFields} />}

      {/* Scrollable content */}
      <div
        ref={contentRef}
        tabIndex={-1}
        className={`min-h-0 flex-1 overflow-hidden focus:outline-none ${viewMode === "table" ? "" : "overflow-y-auto overflow-x-hidden"}`}
      >
        <div className={viewMode === "table" ? "h-full" : "pb-1"}>
          {isLoading && <LoadingSkeleton />}
          {!isLoading && error && <ErrorState error={error} />}
          {showContent && !hasData && <EmptyState />}
          {hasData && viewMode === "list" && (
            <DataListView
              data={data}
              piiFields={piiFields}
              hiddenColumns={hiddenColumns}
              rowActions={rowActions}
            />
          )}
          {hasData && viewMode === "json" && (
            <DataJsonView data={data} piiFields={piiFields} hiddenColumns={hiddenColumns} />
          )}
          {hasData && viewMode === "table" && (
            <DataTableView
              data={data}
              piiFields={piiFields}
              hiddenColumns={hiddenColumns}
              rowActions={rowActions}
            />
          )}
        </div>
      </div>

      {/* Pagination */}
      {showPagination && (
        <DataPagination
          pageNo={pageNo}
          pageSize={pageSize}
          totalPages={totalPages}
          totalCount={totalCount}
          isLoading={isLoading}
          onPageChange={handlePageChange}
          onPageSizeChange={handlePageSizeChange}
        />
      )}

      {isDrawerLoaded && (
        <Suspense fallback={null}>
          <RecordEditDrawer
            target={editTarget}
            pii={drawerPii}
            hasUnpublishedChanges={hasUnpublishedChanges}
            onClose={() => setEditTarget(null)}
            onRefetch={() => refetchCurrentPage()}
            onCloseAutoFocus={restoreFocus}
          />
        </Suspense>
      )}
      {isImportLoaded && (
        <Suspense fallback={null}>
          <DataImportPanel
            open={isImportOpen}
            onOpenChange={setIsImportOpen}
            schemaName={schemaName}
            rawIntrospection={rawIntrospection}
            introspectionPending={introspectionPending}
            hasUnpublishedChanges={hasUnpublishedChanges}
            referenceFieldPaths={referenceFieldPaths}
            onRunningChange={setIsImportRunning}
            onImported={() => refetchCurrentPage()}
            returnFocusRef={importButtonRef}
          />
        </Suspense>
      )}
      <DeleteRecordDialog
        open={deleteTarget !== null}
        isDeleting={isDeleting}
        onCancel={() => setDeleteTarget(null)}
        onConfirm={() => void confirmDelete()}
        onCloseAutoFocus={restoreFocus}
      />
    </div>
  );
}
