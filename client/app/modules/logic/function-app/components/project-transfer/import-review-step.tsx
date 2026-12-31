import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Loader2 } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import {
  FUNCTION_APP_MODULE,
  shortId,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import {
  accessChecks,
  buildApplyRequest,
  isIncluded,
  missingNames,
  reviewCounts,
  unresolvedConflicts,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import { ReviewFileCard } from "@/modules/logic/function-app/components/project-transfer/review-file-card";
import {
  NamesPanel,
  PackagesPanel,
  SettingsPanel,
} from "@/modules/logic/function-app/components/project-transfer/review-panels";
import { ReviewTree } from "@/modules/logic/function-app/components/project-transfer/review-tree";
import { useApplyImport } from "@/modules/logic/function-app/components/project-transfer/use-transfer";
import type {
  IImportApplyResult,
  IImportFile,
  IImportPreview,
  IReviewChoices,
  ImportResolution,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

type Tab = "files" | "packages" | "settings" | "names" | "conflicts";

/** Cards start open when the review is small; a big one starts with them closed (opened one by one). */
const OPEN_LIMIT = 30;

const toggled = (set: ReadonlySet<string>, value: string, on: boolean) => {
  const next = new Set(set);
  if (on) next.add(value);
  else next.delete(value);
  return next;
};

interface IImportReviewStepProps {
  preview: IImportPreview;
  choices: IReviewChoices;
  onChoices: (choices: IReviewChoices) => void;
  onBack: () => void;
  onCancel: () => void;
  onDone: (result: IImportApplyResult) => void;
}

/** "From Shop API · Live v7 → into Order Hub · Draft (based on Live v12)". */
const useBaseText = (preview: IImportPreview) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const base = preview.draftBaseCommitId;
  if (!base) return t("TRANSFER.BASED_ON_NOTHING");
  const number = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0).get(base);
  return t("TRANSFER.BASED_ON", { version: number ? `v${number}` : shortId(base) });
};

const TabButton = ({
  tab,
  active,
  label,
  count,
  tone,
  onClick,
}: Readonly<{
  tab: Tab;
  active: boolean;
  label: string;
  count: string;
  tone: string;
  onClick: (tab: Tab) => void;
}>) => (
  <button
    type="button"
    role="tab"
    aria-selected={active}
    onClick={() => onClick(tab)}
    className={cn(
      "flex items-center gap-1.5 border-b-2 px-3.5 py-2 text-sm",
      active ? "border-primary font-semibold" : "border-transparent text-medium-emphasis",
    )}
  >
    <span>{label}</span>
    <span className={cn("rounded-full px-2 py-px text-[11px] font-semibold", tone)}>{count}</span>
  </button>
);

const SummaryBar = ({ preview, viewed }: Readonly<{ preview: IImportPreview; viewed: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const counts = reviewCounts(preview.files);
  const progress = counts.total === 0 ? 0 : Math.round((viewed / counts.total) * 100);
  return (
    <div className="flex flex-wrap items-center gap-3 border-b bg-muted/40 px-6 py-2 text-sm">
      <span>
        <strong>{t("TRANSFER.FILES_COUNT", { count: counts.total })}</strong>{" "}
        <span className="font-semibold text-success">{`+${counts.additions}`}</span>{" "}
        <span className="font-semibold text-error">{`−${counts.deletions}`}</span>
      </span>
      <span className="rounded-full bg-success/10 px-2 py-px text-[11px] font-semibold text-success">
        {t("TRANSFER.CHIP_NEW", { count: counts.added })}
      </span>
      <span className="rounded-full bg-warning-50 px-2 py-px text-[11px] font-semibold text-warning-800">
        {t("TRANSFER.CHIP_CHANGED", { count: counts.changed })}
      </span>
      <span className="rounded-full bg-muted px-2 py-px text-[11px] font-semibold">
        {t("TRANSFER.CHIP_ONLY_HERE", { count: counts.onlyHere })}
      </span>
      <span className="rounded-full bg-red-600 px-2 py-px text-[11px] font-semibold text-white">
        {t("TRANSFER.CHIP_CONFLICT", { count: counts.conflicts })}
      </span>
      <span className="ml-auto text-medium-emphasis">
        {t("TRANSFER.VIEWED_PROGRESS", { viewed, total: counts.total })}
      </span>
      <progress
        className="h-2 w-28 overflow-hidden rounded-sm accent-emerald-600"
        max={100}
        value={progress}
        aria-label={t("TRANSFER.VIEWED")}
      />
    </div>
  );
};

interface IReviewFooterProps {
  unresolved: number;
  checks: number;
  included: number;
  total: number;
  error: string | null;
  busy: boolean;
  onBack: () => void;
  onCancel: () => void;
  onSubmit: () => void;
}

const ReviewFooter = (props: Readonly<IReviewFooterProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <footer className="flex flex-wrap items-center gap-3 border-t bg-muted/40 px-6 py-3">
      {props.unresolved > 0 && (
        <span className="text-sm font-semibold text-error">
          {t("TRANSFER.CONFLICTS_LEFT", { count: props.unresolved })}
        </span>
      )}
      <span className="text-sm text-medium-emphasis">
        {props.checks > 0 && (
          <span>{t("TRANSFER.ACCESS_TO_CHECK", { count: props.checks })} · </span>
        )}
        <span>{t("TRANSFER.INCLUDED_OF", { included: props.included, total: props.total })}</span>
      </span>
      {props.error && <span className="text-sm text-error">{props.error}</span>}
      <span className="ml-auto flex gap-2">
        <Button variant="outline" onClick={props.onBack}>
          {t("TRANSFER.BACK")}
        </Button>
        <Button variant="outline" onClick={props.onCancel}>
          {t("TRANSFER.CANCEL_IMPORT")}
        </Button>
        <Button
          className="gap-2"
          disabled={props.unresolved > 0 || props.busy}
          onClick={props.onSubmit}
        >
          {props.busy && <Loader2 className="h-4 w-4 animate-spin" />}
          <span>{t("TRANSFER.IMPORT_AS_DRAFT")}</span>
        </Button>
      </span>
    </footer>
  );
};

/** Import step 2, like a pull request's "Files changed": tabs, summary, file tree and one card per file. */
export const ImportReviewStep = ({
  preview,
  choices,
  onChoices,
  onBack,
  onCancel,
  onDone,
}: Readonly<IImportReviewStepProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [tab, setTab] = useState<Tab>("files");
  const [selected, setSelected] = useState<string | null>(null);
  const apply = useApplyImport();
  const counts = reviewCounts(preview.files);
  const unresolved = unresolvedConflicts(preview, choices);
  const checks = accessChecks(preview);
  const missing = missingNames(preview).length;
  const changing = preview.files.filter((file) => file.status !== "onlyHere");
  const includedCount = changing.filter((file) => isIncluded(file, choices)).length;
  const baseText = useBaseText(preview);

  const update = (patch: Partial<IReviewChoices>) => onChoices({ ...choices, ...patch });
  const resolve = (path: string, resolution: ImportResolution) =>
    update({ resolutions: { ...choices.resolutions, [path]: resolution } });

  const select = (path: string) => {
    setSelected(path);
    setTab("files");
    document
      .getElementById(`import-file-${path}`)
      ?.scrollIntoView({ block: "start", behavior: "smooth" });
  };

  const submit = () =>
    apply.mutate(
      { previewId: preview.previewId, request: buildApplyRequest(preview, choices) },
      { onSuccess: (result) => onDone(result) },
    );

  const card = (file: IImportFile) => (
    <ReviewFileCard
      key={file.path}
      previewId={preview.previewId}
      file={file}
      projectName={preview.projectName}
      included={
        file.status === "onlyHere" ? isIncluded(file, choices) : !choices.excluded.has(file.path)
      }
      viewed={choices.viewed.has(file.path)}
      resolution={choices.resolutions[file.path]}
      removeOnlyHere={choices.removeOnlyHere}
      defaultOpen={preview.files.length <= OPEN_LIMIT && file.status !== "onlyHere"}
      onInclude={(on) => update({ excluded: toggled(choices.excluded, file.path, !on) })}
      onViewed={(on) => update({ viewed: toggled(choices.viewed, file.path, on) })}
      onResolve={(resolution) => resolve(file.path, resolution)}
    />
  );

  const body = () => {
    if (tab === "packages")
      return (
        <PackagesPanel
          preview={preview}
          choices={choices}
          onTake={(name, take) => update({ packages: { ...choices.packages, [name]: take } })}
        />
      );
    if (tab === "settings") return <SettingsPanel preview={preview} />;
    if (tab === "names") return <NamesPanel preview={preview} />;
    const files =
      tab === "conflicts" ? preview.files.filter((file) => file.conflict) : preview.files;
    if (files.length === 0)
      return (
        <p className="m-auto text-sm text-medium-emphasis">
          {t(tab === "conflicts" ? "TRANSFER.NO_CONFLICTS" : "TRANSFER.NO_FILES")}
        </p>
      );
    return files.map(card);
  };

  const viewedCount = preview.files.filter((file) => choices.viewed.has(file.path)).length;

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <header className="flex flex-col gap-2 border-b px-6 pt-4">
        <div className="flex flex-wrap items-center gap-3">
          <h2 className="text-xl font-semibold">
            {t("TRANSFER.REVIEW_TITLE_START")}{" "}
            <span className="font-mono text-base font-medium text-medium-emphasis">
              {preview.source.fileName ?? preview.source.label}
            </span>{" "}
            {t("TRANSFER.REVIEW_TITLE_END", { project: preview.projectName })}
          </h2>
          <span className="rounded-full bg-violet-600 px-2.5 py-0.5 text-xs font-semibold text-white">
            {t("TRANSFER.STEP_2")}
          </span>
        </div>
        <p className="flex flex-wrap gap-2 text-sm text-medium-emphasis">
          <span>{t("TRANSFER.FROM", { source: preview.source.label })}</span>
          <span>→</span>
          <span>{t("TRANSFER.INTO", { project: preview.projectName, base: baseText })}</span>
          <span className="ml-2">{t("TRANSFER.NOTHING_LIVE")}</span>
        </p>
        <div role="tablist" className="flex flex-wrap">
          <TabButton
            tab="files"
            active={tab === "files"}
            label={t("TRANSFER.TAB_FILES")}
            count={String(counts.total)}
            tone="bg-muted"
            onClick={setTab}
          />
          <TabButton
            tab="packages"
            active={tab === "packages"}
            label={t("TRANSFER.TAB_PACKAGES")}
            count={String(preview.packages.length)}
            tone="bg-warning-50 text-warning-800"
            onClick={setTab}
          />
          <TabButton
            tab="settings"
            active={tab === "settings"}
            label={t("TRANSFER.TAB_SETTINGS")}
            count={String(preview.settings.length)}
            tone="bg-warning-50 text-warning-800"
            onClick={setTab}
          />
          <TabButton
            tab="names"
            active={tab === "names"}
            label={t("TRANSFER.TAB_NAMES")}
            count={t("TRANSFER.MISSING_COUNT", { count: missing })}
            tone="bg-error/10 text-error"
            onClick={setTab}
          />
          <TabButton
            tab="conflicts"
            active={tab === "conflicts"}
            label={t("TRANSFER.TAB_CONFLICTS")}
            count={String(counts.conflicts)}
            tone="bg-red-600 text-white"
            onClick={setTab}
          />
        </div>
      </header>
      <SummaryBar preview={preview} viewed={viewedCount} />
      <div className="grid min-h-0 flex-1 grid-cols-1 md:grid-cols-[280px_minmax(0,1fr)]">
        <ReviewTree
          files={preview.files}
          projectName={preview.projectName}
          selected={selected}
          removeOnlyHere={choices.removeOnlyHere}
          onSelect={select}
          onRemoveOnlyHere={(on) => update({ removeOnlyHere: on })}
        />
        <div
          role="tabpanel"
          className="flex min-h-0 min-w-0 flex-col gap-4 overflow-auto px-6 py-4 [&>*]:shrink-0"
        >
          {body()}
        </div>
      </div>
      <ReviewFooter
        unresolved={unresolved.length}
        checks={checks.length}
        included={includedCount}
        total={changing.length}
        error={apply.isError ? scmErrorMessage(apply.error, t("TRANSFER.APPLY_FAILED")) : null}
        busy={apply.isPending}
        onBack={onBack}
        onCancel={onCancel}
        onSubmit={submit}
      />
    </div>
  );
};
