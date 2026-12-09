import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { ScrollArea } from "@/components/ui-kits/scroll-area/scroll-area";
import { useUpdateRepositories } from "@/hooks/use-project";
import { cn } from "@/lib/utils";
import type { IDomain, IEnvRepository } from "@/models/project.model";
import { showErrorToast, showSuccessToast } from "@seliseblocks/genesis-os/utils";
import { Globe, Info } from "lucide-react";
import { useId, useMemo, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  customDomainOptions,
  type DashboardSection,
  normalize,
  repoCustomDomains,
  scrollToDashboardSection,
} from "./custom-domains";

interface SetCustomDomainDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  repo: IEnvRepository | null;
  domains: IDomain[];
  projectKey: string;
  projectEnv: string;
}

const sameList = (a: string[], b: string[]) =>
  a.length === b.length && a.every((value, index) => value === b[index]);

/**
 * Splits a refusal's `errors` (keyed by host, or by `repoWithDomains`) into the messages that
 * belong to a row, keyed by its host, and the rest, which the error toast shows (D6, C4, C5).
 */
const splitRefusal = (errors: unknown, rows: string[]) => {
  const byRow: Record<string, string> = {};
  if (!errors || typeof errors !== "object" || Array.isArray(errors)) {
    return { byRow, rest: errors };
  }
  const rest: Record<string, unknown> = {};
  for (const [key, message] of Object.entries(errors)) {
    const row = rows.find((value) => normalize(value) === normalize(key));
    if (row && typeof message === "string") byRow[normalize(row)] = message;
    else rest[key] = message;
  }
  return { byRow, rest: Object.keys(rest).length > 0 ? rest : undefined };
};

/**
 * The Custom domains dialog (§4 D1–D9): a checklist of the repository's current domains and the
 * project's verified custom domains. The first ticked domain is the primary; Save sends the whole
 * ticked list in one request, so several domains can be added, reordered or all removed at once.
 */
export const SetCustomDomainDialog = ({
  open,
  onOpenChange,
  repo,
  domains,
  projectKey,
  projectEnv,
}: SetCustomDomainDialogProps) => {
  const { t } = useT("os.dashboard");
  // Set by "Go to Domains": the section is scrolled to once the dialog has closed, instead of
  // focus going back to the button that opened it (which would scroll back to Repositories).
  const goTo = useRef<DashboardSection | null>(null);

  const goToDomains = () => {
    goTo.current = "domains";
    onOpenChange(false);
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent
        onCloseAutoFocus={(event) => {
          if (!goTo.current) return;
          event.preventDefault();
          scrollToDashboardSection(goTo.current);
          goTo.current = null;
        }}
      >
        <DialogHeader>
          <DialogTitle>{t("CUSTOM_DOMAINS_DIALOG.CUSTOM_DOMAINS")}</DialogTitle>
          <DialogDescription className="wrap-break-word">
            {t("CUSTOM_DOMAINS_DIALOG.CHOOSE_THE_VERIFIED_DOMAINS", { repo: repo?.repoName ?? "" })}
          </DialogDescription>
        </DialogHeader>

        {/* key remounts the checklist per repository, so its ticks start from that repository */}
        {repo && (
          <CustomDomainsChecklist
            key={repo.itemId}
            repo={repo}
            domains={domains}
            projectKey={projectKey}
            projectEnv={projectEnv}
            onSaved={() => onOpenChange(false)}
            onCancel={() => onOpenChange(false)}
            onGoToDomains={goToDomains}
          />
        )}
      </DialogContent>
    </Dialog>
  );
};

interface CustomDomainsChecklistProps {
  repo: IEnvRepository;
  domains: IDomain[];
  projectKey: string;
  projectEnv: string;
  onSaved: () => void;
  onCancel: () => void;
  onGoToDomains: () => void;
}

const CustomDomainsChecklist = ({
  repo,
  domains,
  projectKey,
  projectEnv,
  onSaved,
  onCancel,
  onGoToDomains,
}: CustomDomainsChecklistProps) => {
  const { t } = useT("os.dashboard");
  const idPrefix = useId();
  const { mutateAsync, isPending } = useUpdateRepositories();

  const current = useMemo(() => repoCustomDomains(repo), [repo]);
  const rows = useMemo(() => customDomainOptions(current, domains), [current, domains]);
  const [ticked, setTicked] = useState<string[]>(current);
  // Refusal messages per row, keyed by the row's host. Cleared by any tick change (D6).
  const [rowErrors, setRowErrors] = useState<Record<string, string>>({});

  const removed = current.filter((value) => !ticked.includes(value));
  const unchanged = sameList(ticked, current);
  const hasRowErrors = Object.keys(rowErrors).length > 0;

  // Ticking appends, so the primary (the first ticked) only changes when it is unticked (D2).
  const toggle = (value: string, checked: boolean) => {
    setRowErrors({});
    setTicked((list) =>
      checked
        ? [...list.filter((item) => item !== value), value]
        : list.filter((item) => item !== value),
    );
  };

  const handleSave = async () => {
    try {
      const res = await mutateAsync({
        projectKey,
        projectEnv,
        repoWithDomains: [
          { repoId: repo.itemId, repoUrl: repo.repoUrl, customDeploymentDomains: ticked },
        ],
      });
      if (res.isSuccess) {
        showSuccessToast({ description: t("CUSTOM_DOMAINS_DIALOG.CUSTOM_DOMAINS_SAVED") });
        onSaved();
        return;
      }
      const { byRow, rest } = splitRefusal(res.errors, rows);
      setRowErrors(byRow);
      if (rest !== undefined || Object.keys(byRow).length === 0) {
        showErrorToast({ errors: rest ?? res.message });
      }
    } catch (error) {
      if (error && typeof error === "object" && "errors" in error) {
        showErrorToast({ errors: error.errors });
      }
    }
  };

  if (rows.length === 0) {
    return (
      <>
        <EmptyState
          icon={Globe}
          className="border-0 shadow-none"
          title={t("CUSTOM_DOMAINS_DIALOG.NO_VERIFIED_CUSTOM_DOMAINS_YET")}
          description={t("CUSTOM_DOMAINS_DIALOG.ADD_A_DOMAIN_AND_VERIFY")}
          action={
            <Button variant="link" onClick={onGoToDomains}>
              {t("CUSTOM_DOMAINS_DIALOG.GO_TO_DOMAINS")}
            </Button>
          }
        />
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onCancel}>
            {t("common:CANCEL")}
          </Button>
          <Button type="button" disabled>
            {t("common:SAVE")}
          </Button>
        </DialogFooter>
      </>
    );
  }

  const primary = ticked[0];

  return (
    <div className="flex min-w-0 flex-col gap-3">
      <fieldset className="min-w-0">
        <legend className="mb-2 text-sm font-medium text-high-emphasis">
          {t("CUSTOM_DOMAINS_DIALOG.VERIFIED_DOMAINS")}
        </legend>
        <ScrollArea className="[&>[data-radix-scroll-area-viewport]]:max-h-[344px]">
          <div className="flex flex-col gap-2 pr-2">
            {rows.map((value, index) => {
              const isTicked = ticked.includes(value);
              const error = rowErrors[normalize(value)];
              const errorId = `${idPrefix}-error-${index}`;
              return (
                <div key={value}>
                  <label
                    className={cn(
                      "flex min-h-12 cursor-pointer items-center gap-3 rounded-md border border-border px-3.5 py-2",
                      isTicked && "border-primary/40 bg-primary/5",
                      error && "border-destructive bg-destructive/5",
                    )}
                  >
                    <Checkbox
                      checked={isTicked}
                      onCheckedChange={(checked) => toggle(value, checked === true)}
                      aria-invalid={error ? true : undefined}
                      aria-describedby={error ? errorId : undefined}
                    />
                    <span className="min-w-0 flex-1 break-all text-sm text-high-emphasis">
                      {value}
                    </span>
                    {value === primary && (
                      <Badge variant="info" className="shrink-0 rounded-full py-0.5">
                        {t("CUSTOM_DOMAINS_DIALOG.PRIMARY")}
                      </Badge>
                    )}
                  </label>
                  {error && (
                    <p id={errorId} className="mt-1 break-all text-sm text-destructive">
                      {error}
                    </p>
                  )}
                </div>
              );
            })}
          </div>
        </ScrollArea>
      </fieldset>

      {hasRowErrors && (
        <p className="text-sm text-destructive">{t("CUSTOM_DOMAINS_DIALOG.NOTHING_WAS_SAVED")}</p>
      )}

      <p className="text-sm text-medium-emphasis">
        {t("CUSTOM_DOMAINS_DIALOG.SELECTED_UNVERIFIED_DOMAINS_ARE", { count: ticked.length })}{" "}
        <button
          type="button"
          className="text-primary underline-offset-4 hover:underline"
          onClick={onGoToDomains}
        >
          {t("CUSTOM_DOMAINS_DIALOG.DOMAINS")}
        </button>{" "}
        {t("CUSTOM_DOMAINS_DIALOG.FIRST")}
      </p>

      {removed.length > 0 && ticked.length > 0 && (
        <Banner variant="warning" className="mb-0 wrap-break-word">
          {t("CUSTOM_DOMAINS_DIALOG.STAYS_LIVE_UNTIL_THIS", {
            count: removed.length,
            hosts: removed.join(", "),
          })}
        </Banner>
      )}
      {current.length > 0 && ticked.length === 0 && (
        <Banner variant="warning" className="mb-0">
          {t("CUSTOM_DOMAINS_DIALOG.THIS_REPOSITORY_WILL_HAVE_NO")}
        </Banner>
      )}

      <p className="flex items-center gap-2 text-sm text-medium-emphasis">
        <Info className="h-4 w-4 shrink-0" />
        {t("CUSTOM_DOMAINS_DIALOG.CHANGES_APPLY_ON_THE_NEXT")}
      </p>

      <DialogFooter>
        <Button type="button" variant="outline" onClick={onCancel}>
          {t("common:CANCEL")}
        </Button>
        <Button type="button" disabled={unchanged || isPending} onClick={handleSave}>
          {t("common:SAVE")}
        </Button>
      </DialogFooter>
    </div>
  );
};
