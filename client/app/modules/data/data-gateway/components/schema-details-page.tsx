"use client";

import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useQueryClient } from "@tanstack/react-query";
import { ArrowLeft } from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { DataGatewayPageBar } from "@/modules/data/data-gateway/components/page-bar";
import {
  AccessInspector,
  type AccessInspectorPanelHandle,
  type AccessInspectorTarget,
} from "@/modules/data/data-gateway/components/access-inspector";
import { UnsavedAccessChangesDialog } from "@/modules/data/data-gateway/components/access-inspector/unsaved-access-changes-dialog";
import { ValidationInspector, type ValidationInspectorTarget } from "@/modules/data/data-gateway/components/validation-inspector";

import {
  getPolicyDataQueryOptions,
  useCreateSchema,
  isSchemaNotFound,
  useSchemaDetails,
  useSchemaList,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import { useDataGatewaySearchParams } from "@/modules/data/data-gateway/hooks/use-data-gateway-search-params";
import {
  ICreateSchemaDefaultValues,
  ICreateSchemaPayload,
  IGetSchemaDetailsResponse,
  ISchemaDetails,
} from "@/modules/data/data-gateway/models/data-service";
import { createEmptyAccessRuleSet, normalizeAccessRuleSet } from "@/modules/data/data-gateway/utils/schema-access.utils";
import { normalizeSchemaFields } from "@/modules/data/data-gateway/utils/schema-normalization";
import { MOTION, SHELL } from "@/modules/data/data-gateway/utils/motion";
import { useLingeringValue } from "@/modules/data/data-gateway/hooks/use-lingering-value";
import { AddEditSchemaModal } from "@/modules/data/data-gateway/components/add-edit-schema";
import { CreateFirstSchemaPanel } from "@/modules/data/data-gateway/components/create-first-schema-panel";
import { SchemaNotFoundPanel } from "@/modules/data/data-gateway/components/schema-not-found-panel";
import ImportSchemaModal from "@/modules/data/data-gateway/components/import-schema-modal";
import { SchemaBasicInfo } from "@/modules/data/data-gateway/components/schema-basic-info";
import { SchemaRail } from "@/modules/data/data-gateway/components/schema-rail";
import SchemasSidebar, { type DataGatewayListQueryUpdate } from "@/modules/data/data-gateway/components/schema-side-bar";
import SchemaStructureTable from "@/modules/data/data-gateway/components/schema-structure";
import { useT } from "@seliseblocks/genesis-os/i18n";

const EMPTY_SCHEMA: ISchemaDetails = {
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
  projectKey: "",
  isRlsEnabled: false,
  isClsEnabled: false,
  projectShortKey: "",
  totalSchemaReferences: 0,
  schemaReferences: [],
  readAccessLevel: 1,
  writeAccessLevel: 1,
  editAccessLevel: 1,
  deleteAccessLevel: 1,
};

/** The fetched schema in the page's local shape. */
const toSchemaDetails = (res: IGetSchemaDetailsResponse["data"], projectKey: string): ISchemaDetails => ({
  id: res.id,
  schemaName: res.schemaName,
  description: res.description,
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
});

type DataGatewayQueryParams = ReturnType<typeof useDataGatewaySearchParams>[0];

/**
 * The explorer column: one box whose width transitions between the full sidebar and the rail. Both
 * stay mounted (see the comment where the page renders it).
 */
function ExplorerColumn({
  isRightPanelOpen,
  explorerWidth,
  selectedSchemaId,
  queryParams,
  onAddSchema,
  onListQueryChange,
  onExpand,
}: Readonly<{
  isRightPanelOpen: boolean;
  explorerWidth: number;
  selectedSchemaId: string | null | undefined;
  queryParams: DataGatewayQueryParams;
  onAddSchema: () => void;
  onListQueryChange: (update: DataGatewayListQueryUpdate) => void;
  onExpand: () => void;
}>) {
  const filterType = queryParams.type ?? "all";
  return (
    <div
      data-testid="explorer-column"
      data-collapsed={isRightPanelOpen ? "true" : "false"}
      style={
        {
          "--dg-explorer-w": `${explorerWidth}px`,
          "--dg-explorer-open-w": `${SHELL.explorerWidth}px`,
          "--dg-rail-w": `${SHELL.railWidth}px`,
        } as React.CSSProperties
      }
      className={`dg-panel-collapse relative shrink-0 overflow-hidden lg:w-(--dg-explorer-w) ${
        selectedSchemaId ? "hidden lg:block" : "block"
      }`}
    >
      <div
        data-testid="explorer-sidebar-layer"
        aria-hidden={isRightPanelOpen}
        inert={isRightPanelOpen}
        style={{ opacity: isRightPanelOpen ? 0 : 1 }}
        className={`dg-fade-layer h-full w-full lg:w-(--dg-explorer-open-w) ${
          isRightPanelOpen ? "pointer-events-none" : ""
        }`}
      >
        <SchemasSidebar
          onAddSchema={onAddSchema}
          selectedSchemaId={selectedSchemaId}
          filterType={filterType}
          page={queryParams.page}
          pageSize={queryParams.pageSize}
          onListQueryChange={onListQueryChange}
        />
      </div>

      <div
        data-testid="explorer-rail-layer"
        aria-hidden={!isRightPanelOpen}
        inert={!isRightPanelOpen}
        style={{ opacity: isRightPanelOpen ? 1 : 0 }}
        className={`dg-fade-layer absolute inset-y-0 left-0 hidden w-(--dg-rail-w) lg:block ${
          isRightPanelOpen ? "" : "pointer-events-none"
        }`}
      >
        <SchemaRail
          filterType={filterType}
          page={queryParams.page}
          pageSize={queryParams.pageSize}
          selectedSchemaId={selectedSchemaId}
          onSelectSchema={(id) => onListQueryChange({ schemaId: id })}
          onExpand={onExpand}
        />
      </div>
    </div>
  );
}

/** The docked inspector column (see the comment where the page renders it). */
function InspectorColumn({
  isRightPanelOpen,
  inspectorWidth,
  inspectorPanelWidth,
  inspector,
  lingeringInspector,
  accessInspectorRef,
  onCloseInspector,
  validationInspector,
  lingeringValidation,
  onCloseValidation,
}: Readonly<{
  isRightPanelOpen: boolean;
  inspectorWidth: number;
  inspectorPanelWidth: number;
  inspector: AccessInspectorTarget | null;
  lingeringInspector: AccessInspectorTarget | null;
  accessInspectorRef: React.RefObject<AccessInspectorPanelHandle | null>;
  onCloseInspector: () => void;
  validationInspector: ValidationInspectorTarget | null;
  lingeringValidation: ValidationInspectorTarget | null;
  onCloseValidation: () => void;
}>) {
  return (
    <div
      data-testid="inspector-column"
      data-open={isRightPanelOpen ? "true" : "false"}
      aria-hidden={!isRightPanelOpen}
      style={
        {
          "--dg-inspector-w": `${inspectorWidth}px`,
          "--dg-inspector-panel-w": `${inspectorPanelWidth}px`,
          opacity: isRightPanelOpen ? 1 : 0,
        } as React.CSSProperties
      }
      className={`dg-panel-collapse relative hidden min-h-0 shrink-0 overflow-hidden lg:block lg:w-(--dg-inspector-w) ${
        isRightPanelOpen ? "" : "pointer-events-none"
      }`}
    >
      {lingeringInspector && (
        <div
          aria-hidden={!inspector}
          inert={!inspector}
          style={{ opacity: inspector ? 1 : 0 }}
          className={`dg-fade-layer absolute inset-y-0 right-0 flex w-(--dg-inspector-panel-w) min-h-0 ${
            inspector ? "" : "pointer-events-none"
          }`}
        >
          <AccessInspector
            // Remounts on a genuinely different subject (not just a
            // prop tweak on the same one), so a staged-but-unsaved
            // change never leaks from one field's inspector into the
            // next's — the two are otherwise the same component
            // instance in the same tree position.
            key={`${lingeringInspector.schemaId}:${lingeringInspector.level}:${(lingeringInspector.fieldNames ?? []).join(",")}`}
            ref={accessInspectorRef}
            target={lingeringInspector}
            onClose={onCloseInspector}
          />
        </div>
      )}

      {lingeringValidation && (
        <div
          aria-hidden={!validationInspector}
          inert={!validationInspector}
          style={{ opacity: validationInspector ? 1 : 0 }}
          className={`dg-fade-layer absolute inset-y-0 right-0 flex w-(--dg-inspector-panel-w) min-h-0 ${
            validationInspector ? "" : "pointer-events-none"
          }`}
        >
          {/* Keyed per panel and field so a half-filled rule or default never carries over. */}
          <ValidationInspector
            key={`${lingeringValidation.panel ?? "validation"}:${lingeringValidation.schemaId}:${lingeringValidation.fieldName}`}
            target={lingeringValidation}
            onClose={onCloseValidation}
          />
        </div>
      )}
    </div>
  );
}

/**
 * The server's message from a create that failed with a non-2xx response. The HTTP client throws an
 * HttpError whose `errors` holds the parsed response body (see schema-index.utils.ts).
 */
const serverErrorMessage = (error: unknown): string | undefined => {
  const message = (error as { errors?: { message?: unknown } } | null | undefined)?.errors?.message;
  return typeof message === "string" && message.trim() ? message : undefined;
};

/** Which rule of which field the docked validation inspector shows, so its row and button show as open. */
const inspectedRuleOf = (target: ValidationInspectorTarget | null) => {
  if (!target) return null;
  return { panel: target.panel === "default" ? ("default" as const) : ("validation" as const), fieldName: target.fieldName };
};

/**
 * The widths of the shell's two side columns, from which inspector (if any) is open. Their comments
 * explain why the columns are animated by width.
 */
function useShellWidths(
  inspector: AccessInspectorTarget | null,
  validationInspector: ValidationInspectorTarget | null,
) {
  const isRightPanelOpen = Boolean(inspector) || Boolean(validationInspector);

  /**
   * The shell's two side columns are animated by width, not by mounting and
   * unmounting.
   *
   * The previous version swapped them through `AnimatePresence mode="wait"`,
   * which runs the outgoing panel's collapse to completion *before* starting
   * the incoming one's — so the column passed through zero width on the way
   * from the 264px explorer to the 52px rail, and the table lurched out to
   * full width and back. Driving one persistent element's width instead means
   * there is a single, monotonic 264→52 transition and the table's flex box
   * follows it in the same layout pass.
   *
   * The panels inside keep their own fixed widths and are simply clipped, so
   * nothing inside them re-wraps mid-animation.
   */
  const explorerWidth = isRightPanelOpen ? SHELL.railWidth : SHELL.explorerWidth;

  // The width the panel itself is laid out at. It never drops to 0 — only the
  // column around it does — so the panel keeps its shape while being clipped
  // away instead of reflowing its contents down to nothing on close. It
  // lingers past the close for the same reason the contents do: closing the
  // Access always uses its final rule-editor width, including its loading and
  // empty states. Validation keeps the standard inspector width.
  const inspectorPanelWidth =
    useLingeringValue(
      isRightPanelOpen
        ? inspector
          ? SHELL.inspectorWidthExpanded
          : SHELL.inspectorWidth
        : null,
      MOTION.panel,
    ) ?? SHELL.inspectorWidth;

  const inspectorWidth = isRightPanelOpen ? inspectorPanelWidth : 0;

  return { isRightPanelOpen, explorerWidth, inspectorPanelWidth, inspectorWidth };
}

export const SchemaDetailsPage = () => {
  const { t } = useT("data.gateway.schema");
  const queryClient = useQueryClient();
  const [isAddEditSchemaModalOpen, setIsAddEditSchemaModalOpen] = useState(false);
  const [addEditSchemaInstance, setAddEditSchemaInstance] = useState(0);
  // Set only when opened from the empty-canvas's Entity/Child cards, so the
  // modal lands on that kind instead of always defaulting to Entity.
  const [addSchemaKind, setAddSchemaKind] = useState<"Entity" | "DTO" | undefined>(undefined);
  const [isImportModalOpen, setIsImportModalOpen] = useState(false);
  const [importModalInstance, setImportModalInstance] = useState(0);
  // Lifted out of SchemaStructureTable so its trigger can sit beside the
  // Schema Access button in SchemaBasicInfo — a sibling component — instead
  // of in the field table's own header.
  const [isPreviewOpen, setIsPreviewOpen] = useState(false);

  /**
   * Access, docked beside the table. It opens at the rule editor's full width
   * and stays there while rule data loads or the editor opens, avoiding a
   * second horizontal layout shift. The explorer stays folded to a rail for
   * as long as any inspector — this or Validation's — is open.
   */
  const [inspector, setInspector] = useState<AccessInspectorTarget | null>(null);

  // Validations, docked the same way — the two share one column, so opening
  // either one closes the other rather than trying to fit both side by side.
  const [validationInspector, setValidationInspector] = useState<ValidationInspectorTarget | null>(
    null,
  );

  const { isRightPanelOpen, explorerWidth, inspectorPanelWidth, inspectorWidth } = useShellWidths(
    inspector,
    validationInspector,
  );

  // Contents outlive the close by exactly one collapse, so the column shrinks
  // with the panel still drawn in it rather than around an empty box.
  const lingeringInspector = useLingeringValue(inspector, MOTION.panel);
  const lingeringValidation = useLingeringValue(validationInspector, MOTION.panel);

  /**
   * The access inspector's own imperative handle — whether it holds unsaved
   * changes (a staged rule set, a picked-but-not-saved tier), and how to
   * save or discard them. Read only at the moment a close/switch is
   * attempted (see `guardedInspectorAction`), never reactively: a tab's
   * dirty state lives inside `SchemaAccessControlView` and changing it does
   * not re-render this page, so nothing here could stay reactively in sync
   * with it anyway.
   */
  const accessInspectorRef = useRef<AccessInspectorPanelHandle>(null);
  // Set while a close/switch is blocked on an unsaved-changes decision — the
  // action itself (do the actual close, or the actual switch), run once the
  // user picks Save or Discard in the dialog.
  const [pendingInspectorAction, setPendingInspectorAction] = useState<(() => void) | null>(null);
  const [isResolvingUnsavedChanges, setIsResolvingUnsavedChanges] = useState(false);

  /** Runs `action` immediately unless the access inspector is dirty, in which
   *  case it asks Save-or-discard first and runs `action` after. */
  const guardedInspectorAction = useCallback((action: () => void) => {
    if (accessInspectorRef.current?.isDirty()) {
      setPendingInspectorAction(() => action);
      return;
    }
    action();
  }, []);

  const closeInspector = useCallback(() => {
    guardedInspectorAction(() => setInspector(null));
  }, [guardedInspectorAction]);

  const openAccessInspector = useCallback(
    (target: AccessInspectorTarget) => {
      guardedInspectorAction(() => {
        setValidationInspector(null);
        setInspector(target);
      });
    },
    [guardedInspectorAction],
  );

  const openValidationInspector = useCallback(
    (target: ValidationInspectorTarget) => {
      guardedInspectorAction(() => {
        setInspector(null);
        setValidationInspector(target);
      });
    },
    [guardedInspectorAction],
  );

  const closeRightPanel = useCallback(() => {
    guardedInspectorAction(() => {
      setInspector(null);
      setValidationInspector(null);
    });
  }, [guardedInspectorAction]);

  const handleSaveUnsavedChanges = async () => {
    setIsResolvingUnsavedChanges(true);
    const ok = await accessInspectorRef.current?.save();
    setIsResolvingUnsavedChanges(false);
    // A failed save already shows its own error toast — leave the dialog
    // open (and the change staged) so the user can retry rather than losing
    // it silently.
    if (!ok) return;
    pendingInspectorAction?.();
    setPendingInspectorAction(null);
  };

  const handleDiscardUnsavedChanges = () => {
    accessInspectorRef.current?.discard();
    pendingInspectorAction?.();
    setPendingInspectorAction(null);
  };

  // Shared by the sidebar's "+ Add" and the empty-canvas's own "New schema" /
  // Entity / Child triggers, so there's one place that remounts the form.
  const openAddSchemaModal = useCallback((kind?: "Entity" | "DTO") => {
    setAddSchemaKind(kind);
    setAddEditSchemaInstance((n) => n + 1);
    setIsAddEditSchemaModalOpen(true);
  }, []);

  const openImportModal = useCallback(() => {
    setImportModalInstance((n) => n + 1);
    setIsImportModalOpen(true);
  }, []);

  // `type` is purely the Entity/Child list filter now. It used to double as the
  // view switch — absent meant the security landing — which is why a bare
  // /data-gateway bookmark opened the security table instead of the schemas.
  const [queryParams, setQueryParams] = useDataGatewaySearchParams();

  const handleListQueryChange = useCallback(
    (update: DataGatewayListQueryUpdate) => {
      setQueryParams(update, { history: "push" });
    },
    [setQueryParams],
  );

  const selectedSchemaId = queryParams.schemaId;

  // Access shown for the previous schema would be wrong, not just stale, so the
  // inspector closes as the focus moves — during render, before it can paint
  // the wrong subject.
  //
  // Unconditional, not `closeInspector` — that goes through the unsaved-
  // changes guard, which reads a ref, and refs can't be read during render.
  // A confirm dialog also can't sensibly interrupt an in-render schema
  // switch (the id has already changed by the time this runs); that guard is
  // for the close button and for switching which field/schema is inspected
  // while staying on the same schema, not for this.
  const [inspectedSchemaId, setInspectedSchemaId] = useState(selectedSchemaId);
  if (inspectedSchemaId !== selectedSchemaId) {
    setInspectedSchemaId(selectedSchemaId);
    if (inspector) setInspector(null);
    if (validationInspector) setValidationInspector(null);
  }

  const selectedProject = useProjectStore().selectedProject;
  const projectKey = selectedProject?.tenantId ?? "";
  const [schemaDetails, setSchemaDetails] = useState<ISchemaDetails>({
    ...EMPTY_SCHEMA,
    projectKey,
  });

  const {
    data: schemaDetailsQuery,
    isLoading: isSchemaDetailsLoading,
    error: schemaDetailsError,
  } = useSchemaDetails(
    selectedSchemaId ?? "",
    projectKey,
    {
      enabled: Boolean(selectedSchemaId),
    },
  );
  // The selected id has no schema (deleted, a system schema, or another project's). Other errors keep
  // today's rendering. The panel replaces everything that would describe a schema, so nothing loaded
  // for a previously selected one stays on screen under this id.
  const isSelectedSchemaMissing = Boolean(selectedSchemaId) && isSchemaNotFound(schemaDetailsError);
  const { mutateAsync: createSchema } = useCreateSchema();

  // The page bar's own total read (same params, so the same cache entry: no extra request). Until it
  // arrives the panel says "select", so a project with schemas never flashes "your first schema".
  const { data: schemaTotalQuery } = useSchemaList({
    projectKey,
    pageNo: 1,
    pageSize: 1,
    schemaType: "",
  });
  const hasSchemas = schemaTotalQuery?.data?.totalCount !== 0;

  const onSchemaCreate = async (values: ICreateSchemaDefaultValues): Promise<boolean> => {
    try {
      const payload: ICreateSchemaPayload = {
        schemaName: values.schemaName,
        collectionName: values.schemaType == "Entity" ? values.entityName : "",
        schemaType: values.schemaType == "Entity" ? 1 : 2,
        ...(values.description?.trim() ? { description: values.description.trim() } : {}),
        projectKey,
      };

      const res = await createSchema(payload);

      if (res.isSuccess) {
        setQueryParams(
          {
            type: "all",
            schemaId: res.data.itemId,
            page: queryParams.page,
            pageSize: queryParams.pageSize,
          },
          { history: "push" },
        );
        showSuccessToast({ description: t("SCHEMA_DETAILS_PAGE.SCHEMA_ADDED_SUCCESSFULLY") });
        setIsAddEditSchemaModalOpen(false);
        return true;
      } else {
        showErrorToast({ errors: res.errors });
        return false;
      }
    } catch (error) {
      console.error("Error in onSchemaCreate:", error);
      // A 400 carries the server's reason, e.g. a collection name already used by another schema.
      showErrorToast({ errors: [serverErrorMessage(error) ?? t("SCHEMA_DETAILS_PAGE.AN_UNEXPECTED_ERROR_OCCURRED")] });
      return false;
    }
  };

  const onDeleteSchema = () => {
    setSchemaDetails({ ...EMPTY_SCHEMA, projectKey });
    handleListQueryChange({ schemaId: null });
  };

  const backToSchemas = () => handleListQueryChange({ schemaId: null });

  /** Schema two-panel view: set list filter context and focused schema (URL stays in sync with sidebar). */
  const openSchemaInEditor = (schemaId: string | null) => {
    setQueryParams(
      {
        type: "all",
        schemaId,
        page: queryParams.page,
        pageSize: queryParams.pageSize,
      },
      { history: "push" },
    );
  };

  // Warm policy cache for access drawers (query key is parent schemaName for all column rules).
  useEffect(() => {
    if (!selectedSchemaId || !projectKey) return;
    const schemaName = schemaDetailsQuery?.data?.schemaName;
    if (!schemaName) return;
    void queryClient.prefetchQuery(getPolicyDataQueryOptions(schemaName, projectKey));
  }, [selectedSchemaId, projectKey, schemaDetailsQuery?.data?.schemaName, queryClient]);

  // Load the fetched schema into local state whenever the server data (or project) changes.
  const loadedSchemaData = schemaDetailsQuery?.data;
  const [loadedFrom, setLoadedFrom] = useState<{
    data: typeof loadedSchemaData;
    projectKey: typeof projectKey;
  } | null>(null);
  if (loadedFrom === null || loadedFrom.data !== loadedSchemaData || loadedFrom.projectKey !== projectKey) {
    setLoadedFrom({ data: loadedSchemaData, projectKey });
    if (schemaDetailsQuery?.data) setSchemaDetails(toSchemaDetails(schemaDetailsQuery.data, projectKey));
  }

  return (
    <>
      <div className="flex flex-col gap-4 lg:h-full lg:min-h-0">
        <DataGatewayPageBar />

        {/* ── Schema two-panel view ── */}
        <div className="flex flex-col gap-4 pt-0 lg:min-h-0 lg:flex-1 lg:flex-row lg:items-stretch">
          {/* ── Explorer column ──
              One box whose width transitions between the full sidebar and the
              rail. Both panels stay mounted: the sidebar sits in normal flow
              (so this column still has a height on mobile, where the rail does
              not exist) and the rail overlays it on lg. Cross-fading them in
              place, rather than swapping them, also means the sidebar's search
              box and scroll position survive a collapse. */}
          <ExplorerColumn
            isRightPanelOpen={isRightPanelOpen}
            explorerWidth={explorerWidth}
            selectedSchemaId={selectedSchemaId}
            queryParams={queryParams}
            onAddSchema={() => openAddSchemaModal()}
            onListQueryChange={handleListQueryChange}
            onExpand={closeRightPanel}
          />

          {/* Main content.
              Deliberately *not* animated. It is a flex child of the same row
              as the two columns, so it re-measures in the very layout pass
              their width transition drives — free, frame-accurate, and without
              running a `layout` animation over a subtree that holds the whole
              field table. */}
          <div
            className={`flex w-full min-w-0 flex-col gap-4 lg:h-full lg:flex-1 lg:overflow-hidden ${
              !selectedSchemaId ? "hidden lg:flex" : "block lg:flex"
            }`}
          >
            {/* Mobile / tablet header (narrow shell) */}
            <div className="flex min-w-0 items-center gap-2 pb-2 lg:hidden">
              <button
                type="button"
                aria-label={t("SCHEMA_DETAILS_PAGE.BACK_TO_SCHEMA_LIST")}
                onClick={() => handleListQueryChange({ schemaId: null })}
              >
                <ArrowLeft className="h-5 w-5" />
              </button>
              {!isSelectedSchemaMissing && (
                <h2 className="min-w-0 truncate text-lg font-semibold">{schemaDetails.schemaName}</h2>
              )}
            </div>

            {/* Mobile: show only when schema selected */}
            <div className={`${selectedSchemaId ? "flex" : "hidden"} flex-col lg:hidden`}>
              {isSelectedSchemaMissing ? (
                <SchemaNotFoundPanel onBackToSchemas={backToSchemas} />
              ) : (
                <>
                  <SchemaBasicInfo
                    {...schemaDetails}
                    onDeleteSuccess={onDeleteSchema}
                    isLoading={isSchemaDetailsLoading}
                    onOpenPreview={() => setIsPreviewOpen(true)}
                  />
                  <SchemaStructureTable
                    {...schemaDetails}
                    isLoading={isSchemaDetailsLoading}
                    onOpenStandaloneSchemaEditor={openSchemaInEditor}
                    isPreviewOpen={isPreviewOpen}
                    onPreviewOpenChange={setIsPreviewOpen}
                    onSchemaGone={onDeleteSchema}
                  />
                </>
              )}
            </div>

            {/* Desktop */}
            <div className="hidden min-h-0 flex-1 flex-col lg:flex">
              {!selectedSchemaId && (
                <CreateFirstSchemaPanel
                  hasSchemas={hasSchemas}
                  onCreateSchema={openAddSchemaModal}
                  onImportSchema={openImportModal}
                />
              )}
              {isSelectedSchemaMissing && <SchemaNotFoundPanel onBackToSchemas={backToSchemas} />}
              {selectedSchemaId && !isSelectedSchemaMissing && (
                <>
                  <SchemaBasicInfo
                    {...schemaDetails}
                    onDeleteSuccess={onDeleteSchema}
                    isLoading={isSchemaDetailsLoading}
                    onOpenPreview={() => setIsPreviewOpen(true)}
                    isAccessPanelOpen={Boolean(inspector)}
                    onOpenSchemaAccess={(tab) =>
                      openAccessInspector({
                        subject: schemaDetails.schemaName,
                        context: t("SCHEMA_DETAILS_PAGE.SCHEMA_ACCESS"),
                        schemaName: schemaDetails.schemaName,
                        schemaId: schemaDetails.id,
                        fields: schemaDetails.fields,
                        level: "row",
                        readAccessLevel: schemaDetails.readAccessLevel,
                        writeAccessLevel: schemaDetails.writeAccessLevel,
                        editAccessLevel: schemaDetails.editAccessLevel,
                        deleteAccessLevel: schemaDetails.deleteAccessLevel,
                        selectedTab: tab,
                      })
                    }
                  />
                  <SchemaStructureTable
                    {...schemaDetails}
                    isLoading={isSchemaDetailsLoading}
                    onOpenStandaloneSchemaEditor={openSchemaInEditor}
                    isPreviewOpen={isPreviewOpen}
                    onPreviewOpenChange={setIsPreviewOpen}
                    inspectedRule={inspectedRuleOf(validationInspector)}
                    onOpenFieldAccess={({ fieldNames, subject, context }) =>
                      openAccessInspector({
                        subject,
                        context,
                        schemaName: schemaDetails.schemaName,
                        schemaId: schemaDetails.id,
                        fields: schemaDetails.fields,
                        level: "column",
                        fieldNames,
                      })
                    }
                    onOpenFieldValidation={({ fieldName, subject, context, schemaName, validationRule, fieldType, enumValues, isArray }) =>
                      openValidationInspector({
                        subject,
                        context,
                        schemaName,
                        fieldName,
                        fieldType,
                        enumValues,
                        isArray,
                        schemaId: schemaDetails.id,
                        projectKey,
                        initialValidationData: validationRule,
                      })
                    }
                    onOpenFieldDefault={({ fieldName, subject, context, schemaName, fieldType, isArray, enumValues, defaultValue }) =>
                      openValidationInspector({
                        panel: "default",
                        subject,
                        context,
                        schemaName,
                        fieldName,
                        fieldType,
                        isArray,
                        enumValues,
                        schemaId: schemaDetails.id,
                        projectKey,
                        initialDefault: defaultValue,
                      })
                    }
                    onEnterEditMode={closeRightPanel}
                    onSchemaGone={onDeleteSchema}
                  />
                </>
              )}
            </div>
          </div>

          {/* ── Docked inspector column ──
              One slot, since Access and Validation are mutually exclusive. The
              column's width is the animated part; the panel inside is pinned
              to the right edge at the column's own target width, so a collapse
              clips it from the left — it slides out from under the table
              rather than being squeezed narrower and re-wrapping its contents
              on the way. Switching Access ⇄ Validation cross-fades in place
              instead of closing the column and reopening it. */}
          <InspectorColumn
            isRightPanelOpen={isRightPanelOpen}
            inspectorWidth={inspectorWidth}
            inspectorPanelWidth={inspectorPanelWidth}
            inspector={inspector}
            lingeringInspector={lingeringInspector}
            accessInspectorRef={accessInspectorRef}
            onCloseInspector={closeInspector}
            validationInspector={validationInspector}
            lingeringValidation={lingeringValidation}
            onCloseValidation={() => setValidationInspector(null)}
          />
        </div>
      </div>

      <Dialog open={isAddEditSchemaModalOpen} onOpenChange={setIsAddEditSchemaModalOpen}>
        {isAddEditSchemaModalOpen && (
          <AddEditSchemaModal
            key={addEditSchemaInstance}
            mode="add"
            defaultValues={
              addSchemaKind ? { schemaName: "", schemaType: addSchemaKind } : undefined
            }
            onSubmit={onSchemaCreate}
            onCancel={() => setIsAddEditSchemaModalOpen(false)}
          />
        )}
      </Dialog>

      <Dialog open={isImportModalOpen} onOpenChange={setIsImportModalOpen}>
        {isImportModalOpen && (
          <ImportSchemaModal
            key={importModalInstance}
            projectKey={projectKey}
            onClose={() => setIsImportModalOpen(false)}
          />
        )}
      </Dialog>

      <Dialog
        open={pendingInspectorAction !== null}
        onOpenChange={(open) => {
          if (!open) setPendingInspectorAction(null);
        }}
      >
        {pendingInspectorAction && (
          <UnsavedAccessChangesDialog
            onSave={() => void handleSaveUnsavedChanges()}
            onDiscard={handleDiscardUnsavedChanges}
            isSaving={isResolvingUnsavedChanges}
          />
        )}
      </Dialog>
    </>
  );
};
