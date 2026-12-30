import { lazy, Suspense, useState } from "react";
import { LoaderCircle, TriangleAlert } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { Alert, AlertDescription } from "@/modules/localization/components/shared/alert/alert";
import ConfirmationModal from "@/modules/localization/components/shared/confirmation-modal/confirmation-modal";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import GlossaryHistoryList from "@/modules/localization/components/glossary/glossary-history-list";
import {
  useFetchLatestGlossary,
  useGetGlossaryHistory,
  useRestoreGlossaryVersion,
} from "@/modules/localization/hooks/use-language-manager";
import { getHttpErrorMessage } from "@/modules/localization/lib/error";
import {
  GLOSSARY_HISTORY_PAGE_SIZES,
  type GlossaryHistoryPageSize,
  type IApiResponse,
  type IGlossaryApproval,
  type IGlossaryHistoryEntry,
} from "@/modules/localization/models/glossary-history";
import type { IGlossary } from "@/modules/localization/models/language";
import {
  formatHistoryDate,
  getCurrentVersionEntryId,
  type GlossaryHistoryLookups,
} from "@/modules/localization/utils/glossary-history";

const LOCALIZATION_GLOSSARY_MODULE = "localization.glossary";

// The changes dialog loads when "View changes" is first pressed, so the term page's bundle stays small (section 5).
const GlossaryHistoryChangesDialog = lazy(
  () => import("@/modules/localization/components/glossary/glossary-history-changes-dialog"),
);

/** `validationErrors` / `errors` property the server uses when the term changed since it was loaded. */
const VERSION_ERROR_PROPERTY = "Version";

const HISTORY_SKELETON_ROW_KEYS = ["history-row-0", "history-row-1", "history-row-2"];

/**
 * One term's history request and its filter state (SPEC41 H1, H5, H9). The term page calls it before it renders, so
 * the history loads alongside the term and never delays it (C10), and the Details card can read `lastApproval` from
 * the same response (one extra call per page, section 5).
 */
export const useGlossaryHistoryState = (glossaryId: string) => {
  const [statusChangesOnly, setStatusChangesOnlyState] = useState(false);
  const [pageNumber, setPageNumber] = useState(0);
  const [pageSize, setPageSizeState] = useState<GlossaryHistoryPageSize>(
    GLOSSARY_HISTORY_PAGE_SIZES[0],
  );
  const query = useGetGlossaryHistory(
    {
      glossaryId,
      pageNumber,
      pageSize,
      ...(statusChangesOnly && { statusChangesOnly: true }),
    },
    !!glossaryId,
  );
  return {
    query,
    statusChangesOnly,
    pageNumber,
    pageSize,
    /** The filter restarts at page 0 (H5). */
    setStatusChangesOnly: (value: boolean) => {
      setStatusChangesOnlyState(value);
      setPageNumber(0);
    },
    setPageNumber,
    /** A new page size restarts at page 0 and keeps the filter (H9). */
    setPageSize: (value: number) => {
      setPageSizeState(value === 50 ? 50 : 20);
      setPageNumber(0);
    },
  };
};

export type GlossaryHistoryState = ReturnType<typeof useGlossaryHistoryState>;

/**
 * "Approved by {name} on {date}" under the status in the Details card (H6, C8): "Approval not recorded" when the term
 * is approved but no approval was recorded, nothing while the history loads or failed.
 */
export const GlossaryApprovalLine = ({
  approval,
  isLoaded,
}: Readonly<{ approval: IGlossaryApproval | null | undefined; isLoaded: boolean }>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  if (!isLoaded) return null;
  if (!approval) {
    return (
      <p className="text-sm text-medium-emphasis">{t("GLOSSARY_HISTORY.APPROVAL_NOT_RECORDED")}</p>
    );
  }
  const date = formatHistoryDate(approval.date);
  return (
    <p className="text-sm text-medium-emphasis">
      {t("GLOSSARY_HISTORY.APPROVED_BY", { name: approval.userName, date: date.date })}
    </p>
  );
};

const errorsOf = (error: unknown): Record<string, unknown> | undefined => {
  const errors = (error as { errors?: unknown } | null)?.errors;
  return errors && typeof errors === "object" ? (errors as Record<string, unknown>) : undefined;
};

const isVersionConflict = (error: unknown) => !!errorsOf(error)?.[VERSION_ERROR_PROPERTY];

const responseHasVersionConflict = (res: IApiResponse | undefined) =>
  !!res?.validationErrors?.some((e) => e.propertyName === VERSION_ERROR_PROPERTY);

interface GlossaryHistoryCardProps {
  glossary: IGlossary;
  history: GlossaryHistoryState;
  lookups: GlossaryHistoryLookups;
}

/**
 * The term page's History card (SPEC41): the term's changes, newest first, with the "Status changes only" filter,
 * "View changes" and, for `glossary::manage`, "Restore this version". Its loading, error and restore states stay
 * inside the card, so the rest of the term page keeps working (C6).
 */
const GlossaryHistoryCard = ({
  glossary,
  history,
  lookups,
}: Readonly<GlossaryHistoryCardProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  // Restoring changes the term: `glossary::manage`, like Edit (the API checks `glossary::save`).
  const canManage = useCan()("glossary", "manage");
  const { query, statusChangesOnly, pageNumber, pageSize } = history;
  const { data, isLoading, isError, isFetching, refetch } = query;
  const { mutateAsync: restore, isPending: isRestoring } = useRestoreGlossaryVersion();
  const fetchLatestGlossary = useFetchLatestGlossary();
  const [viewedEntry, setViewedEntry] = useState<IGlossaryHistoryEntry | null>(null);
  // Once loaded, the dialog stays mounted, so closing it animates and returns focus (C12).
  const [hasViewedChanges, setHasViewedChanges] = useState(false);
  const [confirmEntry, setConfirmEntry] = useState<IGlossaryHistoryEntry | null>(null);
  const [hasConflict, setHasConflict] = useState(false);
  const [isReloading, setIsReloading] = useState(false);
  const [announcement, setAnnouncement] = useState("");

  const entries = data?.items ?? [];
  const totalCount = data?.totalCount ?? 0;
  // Only the first page can hold the newest entry of the current version.
  const currentEntryId =
    pageNumber === 0 ? getCurrentVersionEntryId(entries, glossary.version) : undefined;

  const confirmRestore = async () => {
    if (!confirmEntry) return;
    try {
      const res = await restore({
        historyItemId: confirmEntry.itemId,
        version: glossary.version ?? 0,
      });
      setConfirmEntry(null);
      if (res?.success === false) {
        if (responseHasVersionConflict(res)) {
          setHasConflict(true);
        } else {
          showErrorToast({ errors: res.validationErrors?.[0]?.errorMessage || res.errorMessage });
        }
        return;
      }
      setHasConflict(false);
      // The new Restored entry is the newest: back to the first page to show it (H8).
      history.setPageNumber(0);
      setAnnouncement(t("GLOSSARY_HISTORY.RESTORED"));
      toast({
        variant: "success",
        title: t("common:SUCCESS"),
        description: t("GLOSSARY_HISTORY.RESTORED"),
      });
    } catch (error) {
      setConfirmEntry(null);
      if (isVersionConflict(error)) {
        // Nothing is refetched until Reload (C3).
        setHasConflict(true);
        return;
      }
      toast({
        variant: "destructive",
        title: t("common:ERROR"),
        description: getHttpErrorMessage(error),
      });
    }
  };

  const reloadLatest = async () => {
    setIsReloading(true);
    try {
      await fetchLatestGlossary(glossary.itemId);
      await refetch();
      setHasConflict(false);
    } catch (error) {
      toast({
        variant: "destructive",
        title: t("common:ERROR"),
        description: getHttpErrorMessage(error),
      });
    } finally {
      setIsReloading(false);
    }
  };

  const renderContent = () => {
    if (isLoading) {
      return (
        <div className="flex flex-col gap-2">
          {HISTORY_SKELETON_ROW_KEYS.map((rowKey) => (
            <Skeleton key={rowKey} className="h-12 w-full rounded-sm" />
          ))}
        </div>
      );
    }

    if (isError || !data) {
      return (
        <div role="alert" className="flex flex-wrap items-center gap-2">
          <p className="text-sm text-medium-emphasis">{t("GLOSSARY_HISTORY.LOAD_FAILED")}</p>
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => void refetch()}
            disabled={isFetching}
          >
            {isFetching && <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />}
            {t("common:RETRY")}
          </Button>
        </div>
      );
    }

    if (entries.length === 0) {
      return (
        <p className="text-sm text-medium-emphasis">
          {statusChangesOnly ? t("GLOSSARY_HISTORY.EMPTY_STATUS") : t("GLOSSARY_HISTORY.EMPTY")}
        </p>
      );
    }

    return (
      <>
        <GlossaryHistoryList
          entries={entries}
          lookups={lookups}
          currentVersion={glossary.version}
          currentEntryId={currentEntryId}
          canManage={canManage}
          isRestoring={isRestoring}
          onViewChanges={(entry) => {
            setHasViewedChanges(true);
            setViewedEntry(entry);
          }}
          onRestore={setConfirmEntry}
        />
        {totalCount > GLOSSARY_HISTORY_PAGE_SIZES[0] && (
          <div className="flex flex-col gap-3 border-t pt-3 md:flex-row md:items-center md:justify-end">
            <Pagination
              page={pageNumber}
              pageSize={pageSize}
              totalCount={totalCount}
              pageSizeOptions={GLOSSARY_HISTORY_PAGE_SIZES}
              onChange={history.setPageNumber}
              onPageSizeChange={history.setPageSize}
            />
          </div>
        )}
      </>
    );
  };

  const confirmDate = confirmEntry ? formatHistoryDate(confirmEntry.createDate) : null;

  return (
    <Card className="mt-6 rounded-sm shadow-none">
      <CardHeader className="gap-1">
        <div className="flex flex-col gap-2 md:flex-row md:items-center md:justify-between">
          <CardTitle className="text-xl">{t("GLOSSARY_HISTORY.TITLE")}</CardTitle>
          <div className="flex items-center gap-2">
            <Checkbox
              id={`glossary-history-status-only-${glossary.itemId}`}
              checked={statusChangesOnly}
              onCheckedChange={(value) => history.setStatusChangesOnly(value === true)}
            />
            <label
              htmlFor={`glossary-history-status-only-${glossary.itemId}`}
              className="cursor-pointer text-sm text-high-emphasis"
            >
              {t("GLOSSARY_HISTORY.STATUS_CHANGES_ONLY")}
            </label>
          </div>
        </div>
        <p className="text-sm text-medium-emphasis">{t("GLOSSARY_HISTORY.DESCRIPTION")}</p>
      </CardHeader>
      <CardContent className="p-0">
        {hasConflict && (
          <div className="pb-4">
            <Alert variant="destructive">
              <TriangleAlert />
              <AlertDescription>
                <p>{t("GLOSSARY_DETAILS.CONFLICT")}</p>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  className="mt-1"
                  onClick={() => void reloadLatest()}
                  disabled={isReloading}
                >
                  {isReloading && (
                    <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />
                  )}
                  {t("GLOSSARY_DETAILS.RELOAD_LATEST")}
                </Button>
              </AlertDescription>
            </Alert>
          </div>
        )}
        <div>
          <p className="sr-only" aria-live="polite">
            {announcement}
          </p>
          {renderContent()}
        </div>
      </CardContent>

      {hasViewedChanges && (
        <Suspense fallback={null}>
          <GlossaryHistoryChangesDialog
            entry={viewedEntry}
            lookups={lookups}
            onClose={() => setViewedEntry(null)}
          />
        </Suspense>
      )}

      <Dialog
        open={!!confirmEntry}
        onOpenChange={(open) => {
          // A pending restore keeps its dialog open (C5).
          if (!open && !isRestoring) setConfirmEntry(null);
        }}
      >
        {confirmEntry && confirmDate && (
          <ConfirmationModal
            onCancel={() => setConfirmEntry(null)}
            onConfirm={() => void confirmRestore()}
            data={{
              dialogTitle: t("GLOSSARY_HISTORY.RESTORE_TITLE"),
              dialogSubtitle: t("GLOSSARY_HISTORY.RESTORE_CONFIRM", {
                name: glossary.name,
                date: `${confirmDate.date} ${confirmDate.time}`.trim(),
              }),
              confirmButton: t("GLOSSARY_HISTORY.RESTORE_BUTTON"),
              cancelButton: t("common:CANCEL"),
            }}
            buttonState={{ confirm: { disable: isRestoring, loading: isRestoring } }}
          />
        )}
      </Dialog>
    </Card>
  );
};

export default GlossaryHistoryCard;
