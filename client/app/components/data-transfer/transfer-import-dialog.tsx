import { useRef, useState } from "react";
import { ChevronDown, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import {
  ImportDropZone,
  ImportChangeRow,
  ImportStatusChip,
  ImportValuePair,
  ImportSteps,
  transferErrorText,
  type ImportRowChoice,
  type PreviewRow,
} from "@/components/import-review";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import {
  DATA_TRANSFER_MODULE,
  transferJobReasonText,
} from "@/components/data-transfer/transfer-job-reason-text";
import {
  TRANSFER_REVIEW_AGAIN_CODES,
  type TransferImportPreview,
  type TransferStoredFile,
} from "@/components/data-transfer/transfer-import";
import {
  useTransferImport,
  type TransferImportApi,
} from "@/components/data-transfer/use-transfer-import";

type Props = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** The dialog title, already translated, e.g. "Import languages and modules". */
  title: string;
  api: TransferImportApi<unknown, unknown>;
  /** Called when the import job is queued. */
  onStarted?: () => void;
};

type Values = Record<string, Record<string, string>>;

/** A row that can be ticked: new rows are created, changed rows updated; same and blocked rows have nothing to do. */
const tickable = (row: PreviewRow) => row.status === "new" || row.status === "changed";

/** A changed value as text: plain for a string or number, formatted JSON for a list or object. */
const shownJson = (value: unknown): string | null => {
  if (value === null || value === undefined) return null;
  return typeof value === "object" ? JSON.stringify(value, null, 2) : String(value);
};

const errorText = (error: unknown) => transferErrorText(transferErrorBody(error) ?? { code: "" });

/**
 * The import dialog of a tick-only area (story #258): choose a file, which goes to project storage, review one row per
 * item, tick what to create or update, type any secret the file leaves out, and queue the import. Nothing is saved
 * before Import; the job checks every row again.
 */
export const TransferImportDialog = ({ open, onOpenChange, title, api, onStarted }: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const inputRef = useRef<HTMLInputElement>(null);
  // Bumped on every pick and reset: an answer for an older file is dropped.
  const ticket = useRef(0);
  const [stored, setStored] = useState<TransferStoredFile | null>(null);
  const [preview, setPreview] = useState<TransferImportPreview<unknown> | null>(null);
  const [ticked, setTicked] = useState<Record<string, boolean>>({});
  const [values, setValues] = useState<Values>({});
  const [error, setError] = useState<string | null>(null);
  const [opened, setOpened] = useState<Record<string, boolean>>({});
  const { read, preview: previewMutation, apply } = useTransferImport(api, onStarted);

  const reset = () => {
    ticket.current += 1;
    setStored(null);
    setPreview(null);
    setTicked({});
    setValues({});
    setError(null);
  };

  const close = () => {
    reset();
    onOpenChange(false);
  };

  const runPreview = async (file: TransferStoredFile, mine = ticket.current) => {
    try {
      const answer = await previewMutation.mutateAsync(file);
      if (mine !== ticket.current) return;
      setPreview(answer);
      setTicked(Object.fromEntries(answer.rows.map((row) => [row.key, tickable(row)])));
    } catch (failure) {
      if (mine === ticket.current) setError(errorText(failure));
    }
  };

  const pick = async (files: File[]) => {
    reset();
    const mine = ticket.current;
    const chosen = files[0];
    if (!chosen) return;
    if (files.length > 1) {
      setError(t("IMPORT.ONE_FILE"));
      return;
    }
    try {
      const next = await read.mutateAsync(chosen);
      if (mine !== ticket.current) return;
      setStored(next);
      await runPreview(next, mine);
    } catch (failure) {
      if (mine === ticket.current) setError(errorText(failure));
    }
  };

  const rows = preview?.rows ?? [];
  const chosen = rows.filter((row) => tickable(row) && ticked[row.key]);

  const confirm = async () => {
    if (!preview) return;
    setError(null);
    const choices: ImportRowChoice[] = chosen.map((row) => {
      const typed = Object.entries(values[row.key] ?? {}).filter(([, value]) => value !== "");
      return {
        key: row.key,
        action: row.status === "new" ? "create" : "update",
        currentHash: row.status === "changed" ? row.currentHash : undefined,
        fields: typed.length ? Object.fromEntries(typed) : undefined,
      };
    });
    try {
      await apply.mutateAsync({
        fileId: preview.fileId,
        contentHash: preview.contentHash,
        rows: choices,
      });
      close();
    } catch (failure) {
      setError(errorText(failure));
      const code = transferErrorBody(failure)?.code;
      if (code && TRANSFER_REVIEW_AGAIN_CODES.has(code))
        await runPreview({ fileId: preview.fileId });
    }
  };

  const busy = read.isPending || previewMutation.isPending;
  const count = (status: PreviewRow["status"]) =>
    rows.filter((row) => row.status === status).length;

  const rowText = (row: PreviewRow) => {
    if (row.status === "blocked") return transferJobReasonText(row.reasonCode, row.reasonValues);
    if (row.status === "changed") return t("IMPORT.CHANGES", { count: row.changes?.length ?? 0 });
    return null;
  };

  const setValue = (key: string, field: string, value: string) =>
    setValues((current) => ({ ...current, [key]: { ...current[key], [field]: value } }));

  return (
    <Dialog open={open} onOpenChange={(next) => (next ? onOpenChange(true) : close())}>
      <DialogContent className="flex max-h-[85vh] flex-col sm:max-w-2xl">
        <DialogHeader className="space-y-3">
          <DialogTitle>{title}</DialogTitle>
          <ImportSteps current={preview ? 1 : 0} />
        </DialogHeader>

        <input
          ref={inputRef}
          type="file"
          accept=".json,application/json"
          className="hidden"
          aria-label={t("IMPORT.FILE")}
          onChange={(event) => {
            const files = Array.from(event.target.files ?? []);
            event.target.value = "";
            void pick(files);
          }}
        />

        {preview ? (
          <div className="flex min-h-0 flex-1 flex-col gap-3">
            <p className="text-sm text-medium-emphasis">
              {t("IMPORT.SUMMARY", {
                new: count("new"),
                changed: count("changed"),
                same: count("same"),
                blocked: count("blocked"),
              })}
            </p>
            <ul
              className="min-h-0 flex-1 divide-y overflow-y-auto rounded-md border"
              data-testid="transfer-import-rows"
            >
              {rows.map((row) => {
                const on = tickable(row) && !!ticked[row.key];
                return (
                  <li key={row.key} className="flex flex-col gap-2 px-4 py-2.5">
                    <div className="flex items-center gap-3">
                      <Checkbox
                        checked={on}
                        disabled={!tickable(row) || apply.isPending}
                        aria-label={t("IMPORT.TICK", { name: row.name ?? row.key })}
                        onCheckedChange={(next) =>
                          setTicked((current) => ({ ...current, [row.key]: next === true }))
                        }
                      />
                      <span className="min-w-0 flex-1 truncate text-sm font-medium">
                        {row.name ?? row.key}
                      </span>
                      {row.status === "changed" && row.changes?.length ? (
                        <button
                          type="button"
                          aria-expanded={!!opened[row.key]}
                          className="flex items-center gap-1 text-xs text-primary hover:underline"
                          onClick={() =>
                            setOpened((current) => ({ ...current, [row.key]: !current[row.key] }))
                          }
                        >
                          {rowText(row)}
                          <ChevronDown
                            aria-hidden="true"
                            className={cn(
                              "h-3.5 w-3.5 transition-transform",
                              !opened[row.key] && "-rotate-90",
                            )}
                          />
                        </button>
                      ) : (
                        <span className="hidden text-xs text-medium-emphasis sm:inline">
                          {rowText(row)}
                        </span>
                      )}
                      <ImportStatusChip status={row.status} />
                    </div>
                    {opened[row.key] && row.changes?.length ? (
                      <div
                        className="flex flex-col gap-1.5 ps-7"
                        data-testid="transfer-import-diff"
                      >
                        {row.changes.map((change) => (
                          <ImportChangeRow key={change.field} label={change.field} wrapLabel>
                            <ImportValuePair
                              mine={shownJson(change.mine)}
                              incoming={shownJson(change.incoming)}
                            />
                          </ImportChangeRow>
                        ))}
                      </div>
                    ) : null}
                    {on && row.fields.length > 0 ? (
                      <div className="flex flex-col gap-1.5 ps-7">
                        {row.fields.map((field) => (
                          <Input
                            key={field.field}
                            type="password"
                            autoComplete="new-password"
                            aria-label={t("IMPORT.SECRET", { field: field.field })}
                            placeholder={t("IMPORT.SECRET", { field: field.field })}
                            value={values[row.key]?.[field.field] ?? ""}
                            disabled={apply.isPending}
                            onChange={(event) => setValue(row.key, field.field, event.target.value)}
                          />
                        ))}
                      </div>
                    ) : null}
                  </li>
                );
              })}
            </ul>
          </div>
        ) : (
          <ImportDropZone
            disabled={busy}
            onBrowse={() => inputRef.current?.click()}
            onDropFiles={(files) => void pick(files)}
          />
        )}

        {busy ? (
          <p className="flex items-center gap-2 text-sm text-medium-emphasis">
            <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
            {t("IMPORT.READING")}
          </p>
        ) : null}
        {error ? (
          <Banner variant="destructive">
            {error}
            {stored && !preview ? (
              <Button
                type="button"
                size="xs"
                variant="outline"
                className="ms-2"
                onClick={() => {
                  setError(null);
                  void runPreview(stored);
                }}
              >
                {t("common:RETRY")}
              </Button>
            ) : null}
          </Banner>
        ) : null}

        <DialogFooter>
          <Button type="button" variant="outline" disabled={apply.isPending} onClick={close}>
            {t("common:CANCEL")}
          </Button>
          <Button
            type="button"
            disabled={!preview || chosen.length === 0 || apply.isPending}
            onClick={() => void confirm()}
          >
            {apply.isPending ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : null}
            {t("IMPORT.IMPORT", { count: chosen.length })}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
