import { useState } from "react";
import { CaseSensitive, ChevronDown, ChevronRight } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { revealInFile } from "@/modules/logic/function-app/components/problems/reveal";
import { countHits, MIN_QUERY, searchFiles, type ISearchFile, type ISearchHit } from "@/modules/logic/function-app/components/search-view/search-model";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";

const Hit = ({ path, hit }: Readonly<{ path: string; hit: ISearchHit }>) => (
  <button type="button" className="wbx-hit" onClick={() => revealInFile(path, hit.line, hit.column)}>
    <span className="wbx-hit-line">{hit.line}</span>
    <span className="wbx-hit-text">
      {hit.text.slice(0, hit.start)}
      <mark>{hit.text.slice(hit.start, hit.end)}</mark>
      {hit.text.slice(hit.end)}
    </span>
  </button>
);

const FileResults = ({ file }: Readonly<{ file: ISearchFile }>) => {
  const [open, setOpen] = useState(true);
  const Chevron = open ? ChevronDown : ChevronRight;
  return (
    <div>
      <button type="button" className="wbx-hit-file" aria-expanded={open} onClick={() => setOpen(!open)}>
        <Chevron className="h-3.5 w-3.5 shrink-0" />
        <span className="wbx-item-text">{file.path}</span>
        <span className="wbx-tag">{file.hits.length}</span>
      </button>
      {open && file.hits.map((hit) => <Hit key={`${hit.line}-${hit.column}`} path={file.path} hit={hit} />)}
    </div>
  );
};

/** Search side bar view: text in all workspace files, grouped by file; a result opens the file at that line. */
export const SearchView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { snapshot, isLoading } = useWorkspaceSnapshot();
  const [query, setQuery] = useState("");
  const [caseSensitive, setCaseSensitive] = useState(false);
  const results = searchFiles(snapshot, query, caseSensitive);
  const typed = query.trim().length >= MIN_QUERY;

  const message = () => {
    if (isLoading) return t("RUNS_PANEL.LOADING");
    if (!typed) return t("RUNS_PANEL.SEARCH_HINT");
    return results.length === 0 ? t("RUNS_PANEL.SEARCH_NONE") : null;
  };

  return (
    <div className="wbx-side">
      <div className="wbx-side-search" style={{ display: "flex", gap: 4 }}>
        <input
          type="search"
          value={query}
          aria-label={t("RUNS_PANEL.SEARCH_LABEL")}
          placeholder={t("RUNS_PANEL.SEARCH_PLACEHOLDER")}
          onChange={(event) => setQuery(event.target.value)}
        />
        <button
          type="button"
          className="wb-icon-btn"
          aria-pressed={caseSensitive}
          title={t("RUNS_PANEL.SEARCH_CASE")}
          aria-label={t("RUNS_PANEL.SEARCH_CASE")}
          style={caseSensitive ? { background: "var(--vs-sel)" } : undefined}
          onClick={() => setCaseSensitive(!caseSensitive)}
        >
          <CaseSensitive className="h-4 w-4" />
        </button>
      </div>
      {typed && results.length > 0 && <p className="wbx-small wbx-muted" style={{ padding: "0 12px 4px" }}>{t("RUNS_PANEL.SEARCH_COUNT", { count: countHits(results), files: results.length })}</p>}
      <div className="wbx-scroll">
        {message() && <p className="wbx-empty">{message()}</p>}
        {results.map((file) => (
          <FileResults key={file.path} file={file} />
        ))}
      </div>
    </div>
  );
};
