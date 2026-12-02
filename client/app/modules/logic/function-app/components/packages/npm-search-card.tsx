import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Check, Loader2, Plus, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { SearchInput } from "@/modules/logic/components/filter-toolbar/search-input/search-input";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { MIN_SEARCH, usePackageSearch } from "@/modules/logic/function-app/hooks/use-packages";
import type { INpmPackageHit } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { formatCompact } from "@/modules/logic/function-app/utils/format";

interface INpmSearchCardProps {
  installed: Record<string, string>;
  onAdd: (hit: INpmPackageHit) => void;
  isSaving: boolean;
}

const HitRow = ({ hit, added, onAdd, disabled }: { hit: INpmPackageHit; added: boolean; onAdd: () => void; disabled: boolean }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="flex items-start justify-between gap-3 px-3 py-2.5">
      <div className="flex min-w-0 flex-col gap-0.5">
        <span className="flex flex-wrap items-center gap-2">
          <code className="font-mono text-sm font-semibold">{hit.name}</code>
          <code className="font-mono text-xs text-medium-emphasis">{hit.version}</code>
        </span>
        {hit.description && <span className="truncate text-xs text-medium-emphasis">{hit.description}</span>}
        <span className="text-xs text-low-emphasis">
          {[hit.license ?? t("PACKAGES.NO_LICENSE"), t("PACKAGES.WEEKLY", { count: formatCompact(hit.weeklyDownloads) })].join(" · ")}
        </span>
      </div>
      <Button size="sm" variant="outline" className="h-8 shrink-0 gap-1.5" disabled={added || disabled} onClick={onAdd}>
        {added ? <Check className="h-3.5 w-3.5" /> : <Plus className="h-3.5 w-3.5" />}
        {added ? t("PACKAGES.ADDED") : t("PACKAGES.ADD")}
      </Button>
    </li>
  );
};

/** "Add from npm": search the registry (through OS) and add a package at its newest version. */
export const NpmSearchCard = ({ installed, onAdd, isSaving }: INpmSearchCardProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState("");
  const search = usePackageSearch(text);
  const hits = search.data ?? [];
  const tooShort = text.trim().length > 0 && text.trim().length < MIN_SEARCH;

  const results = () => {
    if (search.isFetching) {
      return (
        <p className="flex items-center gap-2 py-6 text-sm text-medium-emphasis">
          <Loader2 className="h-4 w-4 animate-spin" />
          {t("PACKAGES.SEARCHING")}
        </p>
      );
    }
    if (search.isError) {
      return (
        <div role="alert" className="flex flex-col items-start gap-2 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
          <span>{errorInfo(search.error).message ?? t("PACKAGES.SEARCH_FAILED")}</span>
          <Button size="sm" variant="outline" className="gap-1.5" onClick={() => search.refetch()}>
            <RotateCcw className="h-3.5 w-3.5" />
            {t("common:RETRY")}
          </Button>
        </div>
      );
    }
    if (tooShort) return <p className="py-4 text-xs text-medium-emphasis">{t("PACKAGES.TYPE_MORE")}</p>;
    if (search.isSuccess && hits.length === 0) return <p className="py-4 text-sm text-medium-emphasis">{t("PACKAGES.NO_RESULTS")}</p>;
    if (!hits.length) return null;
    return (
      <>
        <p className="text-xs text-medium-emphasis">{t("PACKAGES.RESULTS", { count: hits.length })}</p>
        <ul className="flex flex-col divide-y rounded-md border">
          {hits.map((hit) => (
            <HitRow key={hit.name} hit={hit} added={Object.hasOwn(installed, hit.name)} onAdd={() => onAdd(hit)} disabled={isSaving} />
          ))}
        </ul>
      </>
    );
  };

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <span className="text-base font-semibold">{t("PACKAGES.ADD_FROM_NPM")}</span>
        <SearchInput value={text} onChange={setText} placeholder={t("PACKAGES.SEARCH")} aria-label={t("PACKAGES.SEARCH")} />
        {results()}
      </CardContent>
    </Card>
  );
};
