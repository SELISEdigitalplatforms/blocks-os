"use client";

import { useEffect, useId, useMemo, useRef, useState } from "react";
import { ChevronRight, Loader2, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@/components/ui-kits/collapsible/collapsible";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import {
  Drawer,
  DrawerClose,
  DrawerContent,
  DrawerDescription,
  DrawerTitle,
} from "@/components/ui-kits/drawer/drawer";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { RecordFieldInput } from "@/modules/data/data-gateway/components/schema-data/record-field-input";
import {
  buildPatchBody,
  buildSelect,
  checkField,
  describeLoadFailure,
  describeWriteFailure,
  diffChangedFields,
  stripPii,
  toFormValues,
  type FormValue,
  type FormValues,
} from "@/modules/data/data-gateway/components/schema-data/record-form";
import { getRecord, updateRecord } from "@/modules/data/data-gateway/rest/record-api";
import type { PublishedRecordShape } from "@/modules/data/data-gateway/utils/published-record-shape";
import { formatDateTime } from "@/modules/data/lib/date-time";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";

type OkShape = Extract<PublishedRecordShape, { status: "ok" }>;

/** The record to edit, with the entity and published shape as they were when the drawer opened. */
export type EditTarget = { entity: string; itemId: string; shape: OkShape };

const NO_SHAPE: OkShape = {
  status: "ok",
  itemTypeName: "",
  editable: [],
  readOnly: [],
  selectable: [],
  dateTimeFields: [],
};

export type RecordEditDrawerProps = {
  /** The record being edited; null closes the drawer. A new object starts a new load. */
  target: EditTarget | null;
  /** Never selected, stripped from the response, and shown as empty password inputs. */
  pii: ReadonlySet<string>;
  hasUnpublishedChanges: boolean;
  onClose: () => void;
  /** Refetches the list's current page once. */
  onRefetch: () => void;
  /** Moves focus back to the row's "⋯" (or the table) once the drawer has closed. */
  onCloseAutoFocus: (event: Event) => void;
};

type LoadState =
  | { status: "loading" }
  | { status: "error"; message: string }
  | { status: "ready"; initial: FormValues; record: Record<string, unknown> };

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

const EMPTY_VALUE = "—";

function systemValueText(name: string, value: unknown, dateTimeFields: string[]): string {
  if (value === null || value === undefined) return EMPTY_VALUE;
  if (dateTimeFields.includes(name) && typeof value === "string") return formatDateTime(value);
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

function FormSkeleton() {
  return (
    <div className="space-y-4" aria-hidden="true">
      {[1, 2, 3, 4].map((i) => (
        <div key={i} className="space-y-2">
          <Skeleton className="h-3 w-24" />
          <Skeleton className="h-10 w-full" />
        </div>
      ))}
    </div>
  );
}

function SystemFields({
  names,
  record,
  dateTimeFields,
}: Readonly<{ names: string[]; record: Record<string, unknown>; dateTimeFields: string[] }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [open, setOpen] = useState(false);
  const present = names.filter((name) => name in record);
  if (present.length === 0) return null;
  return (
    <Collapsible open={open} onOpenChange={setOpen} className="rounded-md border border-border">
      <CollapsibleTrigger asChild>
        <button
          type="button"
          className="flex w-full items-center gap-1.5 px-3 py-2 text-left text-xs font-medium text-muted-foreground hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary"
        >
          <ChevronRight
            className={cn("h-3.5 w-3.5 shrink-0 transition-transform", open && "rotate-90")}
            aria-hidden="true"
          />
          {t("RECORD_EDIT_DRAWER.SYSTEM_FIELDS")}
        </button>
      </CollapsibleTrigger>
      <CollapsibleContent>
        <dl className="space-y-2 border-t border-border px-3 py-2">
          {present.map((name) => (
            <div key={name} className="flex flex-col gap-0.5">
              <dt className="text-xs font-medium text-muted-foreground">{name}</dt>
              <dd className="break-all font-mono text-xs text-foreground">
                {systemValueText(name, record[name], dateTimeFields)}
              </dd>
            </div>
          ))}
        </dl>
      </CollapsibleContent>
    </Collapsible>
  );
}

function DiscardChangesDialog({
  open,
  onKeepEditing,
  onDiscard,
}: Readonly<{ open: boolean; onKeepEditing: () => void; onDiscard: () => void }>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  return (
    <Dialog open={open} onOpenChange={(next) => !next && onKeepEditing()}>
      <DialogContent className="max-w-md rounded-sm border border-border/40">
        <DialogHeader>
          <DialogTitle className="text-left text-sm font-semibold text-foreground">
            {t("RECORD_EDIT_DRAWER.DISCARD_CHANGES_TITLE")}
          </DialogTitle>
          <DialogDescription className="text-left text-sm text-muted-foreground">
            {t("RECORD_EDIT_DRAWER.DISCARD_CHANGES_DESCRIPTION")}
          </DialogDescription>
        </DialogHeader>
        <DialogFooter className="gap-2">
          <Button variant="outline" size="sm" onClick={onKeepEditing}>
            {t("RECORD_EDIT_DRAWER.CANCEL")}
          </Button>
          <Button variant="destructive" size="sm" onClick={onDiscard}>
            {t("RECORD_EDIT_DRAWER.DISCARD")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

/**
 * The Data tab's "Edit record" drawer: loads the record with one GET, edits the fields of the published schema and
 * saves only the changed ones with one PATCH (spec §4, §6). Loaded lazily, with Monaco, on the first open.
 */
export default function RecordEditDrawer({
  target,
  pii,
  hasUnpublishedChanges,
  onClose,
  onRefetch,
  onCloseAutoFocus,
}: Readonly<RecordEditDrawerProps>) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const idPrefix = useId();
  const [load, setLoad] = useState<LoadState>({ status: "loading" });
  const [values, setValues] = useState<FormValues>({});
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const [isSaving, setIsSaving] = useState(false);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [retryCount, setRetryCount] = useState(0);
  const [focusRequest, setFocusRequest] = useState(0);

  // A new target starts from a clean form (set during render, so the old record never shows for the new one).
  const [prevTarget, setPrevTarget] = useState<EditTarget | null>(null);
  // The last opened record stays on screen while the drawer animates closed.
  const [shown, setShown] = useState<EditTarget | null>(null);
  if (target !== prevTarget) {
    setPrevTarget(target);
    if (target) {
      setShown(target);
      setLoad({ status: "loading" });
      setValues({});
      setServerErrors({});
      setIsSaving(false);
      setConfirmDiscard(false);
    }
  }

  const shape = (target ?? shown)?.shape ?? NO_SHAPE;
  const entity = (target ?? shown)?.entity ?? "";

  const isMountedRef = useRef(false);
  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
    };
  }, []);

  // One GET per open (and per Retry). Closing or switching the record aborts it, and a late answer is ignored.
  const loadSeqRef = useRef(0);
  const itemId = (target ?? shown)?.itemId;
  useEffect(() => {
    if (!target) return;
    loadSeqRef.current += 1;
    const seq = loadSeqRef.current;
    const controller = new AbortController();
    const isCurrent = () =>
      isMountedRef.current && seq === loadSeqRef.current && !controller.signal.aborted;

    getRecord(
      target.entity,
      target.itemId,
      buildSelect(target.shape.selectable, pii),
      controller.signal,
    ).then((result) => {
      if (!isCurrent()) return;
      if (result.ok) {
        const record = stripPii(result.record, pii);
        const initial = toFormValues(record, result.bodyText, target.shape.editable, pii);
        setLoad({ status: "ready", initial, record });
        setValues(initial);
        return;
      }
      const outcome = describeLoadFailure(result, t);
      if (outcome.kind === "inline") {
        setLoad({ status: "error", message: outcome.message });
      } else if (outcome.kind !== "none") {
        showErrorToast({ title: t("RECORD_EDIT_DRAWER.LOAD_FAILED"), errors: outcome.toast });
        onClose();
        if (outcome.kind === "gone") onRefetch();
      }
    });
    return () => controller.abort();
    // A new target object or Retry loads again; the PII set is read as it is when it opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [target, retryCount]);

  const editableNames = useMemo(() => shape.editable.map((field) => field.name), [shape]);
  const initial = load.status === "ready" ? load.initial : {};
  const changed =
    load.status === "ready" ? diffChangedFields(shape.editable, initial, values, pii) : [];
  const clientIssues = Object.fromEntries(
    shape.editable
      .map(
        (field) =>
          [
            field.name,
            checkField(field, initial[field.name], values[field.name], pii.has(field.name)),
          ] as const,
      )
      .filter(([, issue]) => issue !== null),
  );
  const hasIssues = Object.keys(clientIssues).length > 0;
  const canSave = load.status === "ready" && !isSaving && changed.length > 0 && !hasIssues;

  const fieldId = (name: string) => `${idPrefix}-field-${editableNames.indexOf(name)}`;

  // Focus the first field the gateway refused, once its error is on screen.
  useEffect(() => {
    if (focusRequest === 0) return;
    const first = editableNames.find((name) => serverErrors[name]);
    if (first) document.getElementById(fieldId(first))?.focus();
    // Only a new save failure moves focus.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focusRequest]);

  const setValue = (name: string, value: FormValue) => {
    setValues((current) => ({ ...current, [name]: value }));
    setServerErrors((current) => {
      if (!(name in current)) return current;
      const { [name]: _removed, ...rest } = current;
      return rest;
    });
  };

  const requestClose = () => {
    if (isSaving) return;
    if (changed.length > 0) {
      setConfirmDiscard(true);
      return;
    }
    onClose();
  };

  const save = async () => {
    if (!target || !canSave) return;
    setIsSaving(true);
    const result = await updateRecord(
      entity,
      target.itemId,
      buildPatchBody(shape.editable, changed, values),
    );
    if (isMountedRef.current) setIsSaving(false);
    if (result.ok) {
      showSuccessToast({ description: t("RECORD_EDIT_DRAWER.RECORD_SAVED") });
      onClose();
      onRefetch();
      return;
    }
    const outcome = describeWriteFailure(result, editableNames, t);
    if (outcome.toast.length > 0) {
      showErrorToast({ title: t("RECORD_EDIT_DRAWER.SAVE_FAILED"), errors: outcome.toast });
    }
    if (outcome.close) onClose();
    if (outcome.refetch) onRefetch();
    if (isMountedRef.current && Object.keys(outcome.fieldErrors).length > 0) {
      setServerErrors(outcome.fieldErrors);
      setFocusRequest((n) => n + 1);
    }
  };

  const errorFor = (name: string): string | undefined => {
    if (serverErrors[name]) return serverErrors[name];
    const issue = clientIssues[name];
    return issue ? t(issue.key, issue.params) : undefined;
  };

  const renderBody = () => {
    if (load.status === "loading") return <FormSkeleton />;
    if (load.status === "error") {
      return (
        <div
          role="alert"
          className="flex flex-col items-start gap-2 rounded-md border border-border p-3"
        >
          <p className="text-sm font-medium text-destructive">
            {t("RECORD_EDIT_DRAWER.LOAD_FAILED")}
          </p>
          <p className="break-words text-xs text-muted-foreground">{load.message}</p>
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => {
              setLoad({ status: "loading" });
              setRetryCount((n) => n + 1);
            }}
          >
            {t("RECORD_EDIT_DRAWER.RETRY")}
          </Button>
        </div>
      );
    }
    return (
      <div className="space-y-4">
        {shape.editable.length === 0 ? (
          <p className="text-sm text-muted-foreground">
            {t("RECORD_EDIT_DRAWER.NO_EDITABLE_FIELDS")}
          </p>
        ) : (
          shape.editable.map((field) => (
            <RecordFieldInput
              key={field.name}
              id={fieldId(field.name)}
              field={field}
              value={values[field.name]}
              onChange={(value) => setValue(field.name, value)}
              error={errorFor(field.name)}
              readOnly={isSaving}
              isPii={pii.has(field.name)}
            />
          ))
        )}
        <SystemFields
          names={shape.readOnly}
          record={load.record}
          dateTimeFields={shape.dateTimeFields}
        />
      </div>
    );
  };

  return (
    <>
      <Drawer
        direction="right"
        open={target !== null}
        onOpenChange={(open) => !open && requestClose()}
        handleOnly
      >
        <DrawerContent
          onCloseAutoFocus={onCloseAutoFocus}
          className="inset-y-0 left-auto right-0 mt-0 h-full w-full rounded-none border-l border-border bg-background md:w-[480px] [&>div:first-child]:hidden"
          style={{ userSelect: "text" }}
        >
          <div className="flex h-full flex-col overflow-hidden">
            <div className="flex shrink-0 items-start justify-between gap-4 border-b border-border px-3 py-3 sm:px-6 sm:py-4">
              <div className="min-w-0 space-y-1">
                <DrawerTitle className="text-sm font-semibold text-foreground">
                  {t("RECORD_EDIT_DRAWER.EDIT_RECORD")}
                </DrawerTitle>
                <DrawerDescription className="sr-only">
                  {t("RECORD_EDIT_DRAWER.DESCRIPTION")}
                </DrawerDescription>
                {itemId !== undefined && (
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <p className="max-w-[320px] truncate font-mono text-xs text-muted-foreground">
                        {itemId}
                      </p>
                    </TooltipTrigger>
                    <TooltipContent className="max-w-xs break-all font-mono text-xs">
                      {itemId}
                    </TooltipContent>
                  </Tooltip>
                )}
                {hasUnpublishedChanges && (
                  <p className="text-xs text-muted-foreground">
                    {t("RECORD_EDIT_DRAWER.UNPUBLISHED_CHANGES_NOTE")}
                  </p>
                )}
              </div>
              <DrawerClose asChild>
                <button
                  type="button"
                  disabled={isSaving}
                  className="inline-flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-muted-foreground transition-colors hover:bg-muted hover:text-foreground disabled:opacity-50"
                  aria-label={t("RECORD_EDIT_DRAWER.CLOSE")}
                >
                  <X className="h-4 w-4" aria-hidden="true" />
                </button>
              </DrawerClose>
            </div>

            <div className="min-h-0 flex-1 overflow-y-auto px-3 py-4 sm:px-6">{renderBody()}</div>

            <div className="sticky bottom-0 flex shrink-0 justify-end gap-2 border-t border-border bg-background px-3 py-3 sm:px-6">
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={isSaving}
                onClick={requestClose}
              >
                {t("RECORD_EDIT_DRAWER.CANCEL")}
              </Button>
              <Button
                type="button"
                size="sm"
                disabled={!canSave}
                aria-busy={isSaving}
                onClick={() => void save()}
              >
                {isSaving && <Loader2 className="mr-1 h-4 w-4 animate-spin" aria-hidden="true" />}
                {t("RECORD_EDIT_DRAWER.SAVE")}
              </Button>
            </div>
          </div>
        </DrawerContent>
      </Drawer>
      <DiscardChangesDialog
        open={confirmDiscard}
        onKeepEditing={() => setConfirmDiscard(false)}
        onDiscard={() => {
          setConfirmDiscard(false);
          onClose();
        }}
      />
    </>
  );
}
