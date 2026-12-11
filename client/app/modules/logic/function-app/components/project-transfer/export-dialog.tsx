import { useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Check, Download, Loader2, Lock } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { useLastLiveDeploy } from "@/modules/logic/function-app/hooks/use-deploys";
import { useDeployerName } from "@/modules/logic/function-app/hooks/use-deployer-name";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { formatRelativeTime } from "@/modules/logic/lib/format";
import {
  formatSize,
  versionLabel,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import {
  useDownloadExport,
  useExportSummary,
} from "@/modules/logic/function-app/components/project-transfer/use-transfer";

type Kind = "draft" | "live" | "version";

const Choice = ({
  value,
  checked,
  children,
}: Readonly<{ value: Kind; checked: boolean; children: ReactNode }>) => (
  <label
    htmlFor={`export-${value}`}
    className={cn(
      "flex cursor-pointer items-center gap-2.5 rounded-lg border px-3 py-2.5 text-sm",
      checked ? "border-primary bg-primary/5" : "border-border",
    )}
  >
    <RadioGroupItem id={`export-${value}`} value={value} />
    {children}
  </label>
);

const ZIP_PARTS = ["CODE", "SETTINGS", "PACKAGES", "NAMES"] as const;

/** The live line: "v12, deployed 2 h ago by Nadia R." (or what is known of it). */
const useLiveText = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const last = useLastLiveDeploy();
  const who = useDeployerName(last?.requestedBy, last?.commitId);
  const live = settings?.deployedCommitId ?? null;
  if (!live) return null;
  const number = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0).get(live);
  const parts = [
    number ? `v${number}` : null,
    last
      ? t("TRANSFER.DEPLOYED_AGO", {
          when: formatRelativeTime(last.finishedAt ?? last.requestedAt),
        })
      : null,
    who ? t("TRANSFER.BY", { name: who }) : null,
  ];
  return parts.filter(Boolean).join(" · ");
};

/** Export (More ▾ › Move code): pick Draft, Live or a saved version and download one zip; values never leave. */
export const ExportDialog = ({ onClose }: Readonly<{ onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const { data: versions } = useVersions(VERSIONS_PAGE);
  const liveText = useLiveText();
  const [kind, setKind] = useState<Kind>("draft");
  const [commitId, setCommitId] = useState<string | null>(null);
  const numbers = versionNumbers(versions?.items ?? [], versions?.totalCount ?? 0);
  const picked = commitId ?? versions?.items[0]?.id ?? null;
  const changes = changeCount(workspace);
  const hasLive = !!settings?.deployedCommitId;

  const version = kind === "version" ? picked : kind;
  const summary = useExportSummary(version);
  const download = useDownloadExport();

  const start = () => {
    if (!version || !summary.data) return;
    download.mutate({ version, fileName: summary.data.fileName }, { onSuccess: onClose });
  };

  const footerText = () => {
    if (summary.isError)
      return (
        <span className="text-error">
          {scmErrorMessage(summary.error, t("TRANSFER.EXPORT_SUMMARY_FAILED"))}
        </span>
      );
    if (!summary.data) return <span>{t("TRANSFER.LOADING")}</span>;
    return (
      <span className="font-mono">{`${summary.data.fileName} · ${formatSize(summary.data.totalBytes)}`}</span>
    );
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-w-xl grid-cols-[minmax(0,1fr)]">
        <DialogHeader>
          <DialogTitle>{t("TRANSFER.EXPORT_TITLE")}</DialogTitle>
          <DialogDescription>{t("TRANSFER.EXPORT_TEXT")}</DialogDescription>
        </DialogHeader>
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-semibold">{t("TRANSFER.WHICH_VERSION")}</h3>
          <RadioGroup
            value={kind}
            onValueChange={(value) => setKind(value as Kind)}
            className="flex flex-col gap-2"
            aria-label={t("TRANSFER.WHICH_VERSION")}
          >
            <Choice value="draft" checked={kind === "draft"}>
              <span>
                <strong>{t("TRANSFER.DRAFT")}</strong> <span>{t("TRANSFER.DRAFT_HINT")}</span>
                {changes > 0 && (
                  <span className="ml-1 text-warning-800">
                    {t("TRANSFER.NOT_DEPLOYED", { count: changes })}
                  </span>
                )}
              </span>
            </Choice>
            {hasLive && (
              <Choice value="live" checked={kind === "live"}>
                <span>
                  <strong>{t("TRANSFER.LIVE")}</strong> {liveText && <span>· {liveText}</span>}
                </span>
              </Choice>
            )}
            {(versions?.items.length ?? 0) > 0 && (
              <Choice value="version" checked={kind === "version"}>
                <strong className="shrink-0">{t("TRANSFER.SAVED_VERSION")}</strong>
                <Select
                  value={picked ?? undefined}
                  onValueChange={(value) => {
                    setCommitId(value);
                    setKind("version");
                  }}
                >
                  <SelectTrigger
                    className="ml-auto h-8 w-auto max-w-[16rem] gap-2 text-xs"
                    aria-label={t("TRANSFER.SAVED_VERSION")}
                  >
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {versions?.items.map((item) => (
                      <SelectItem
                        key={item.id}
                        value={item.id}
                        className="max-w-[min(28rem,90vw)] truncate"
                      >
                        {versionLabel(numbers.get(item.id), item.message)}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Choice>
            )}
          </RadioGroup>
        </section>
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-semibold">{t("TRANSFER.IN_THE_ZIP")}</h3>
          <ul className="divide-y rounded-lg border px-3">
            {ZIP_PARTS.map((part) => (
              <li key={part} className="flex h-9 items-center gap-2.5 text-sm">
                <Check className="h-4 w-4 text-primary" aria-hidden="true" />
                <span>{t(`TRANSFER.ZIP_${part}`)}</span>
                <span className="ml-auto truncate text-xs text-medium-emphasis">
                  {t(`TRANSFER.ZIP_${part}_HINT`)}
                </span>
              </li>
            ))}
          </ul>
          <p className="flex items-center gap-2 rounded-md bg-muted px-3 py-2 text-xs text-medium-emphasis">
            <Lock className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
            <span>{t("TRANSFER.VALUES_STAY")}</span>
          </p>
        </section>
        {download.isError && (
          <p className="text-sm text-error">
            {scmErrorMessage(download.error, t("TRANSFER.EXPORT_FAILED"))}
          </p>
        )}
        <DialogFooter className="items-center sm:justify-between">
          <p className="min-w-0 truncate text-xs text-medium-emphasis">{footerText()}</p>
          <div className="flex gap-2">
            <Button variant="outline" onClick={onClose}>
              {t("TRANSFER.CANCEL")}
            </Button>
            <Button
              className="gap-2"
              disabled={!summary.data || download.isPending}
              onClick={start}
            >
              {download.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <Download className="h-4 w-4" />
              )}
              <span>{t("TRANSFER.DOWNLOAD")}</span>
            </Button>
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
