import { useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, Copy, Search, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { prettyJson } from "@/modules/logic/function-app/hooks/use-function-call";
import { Segmented } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import type { ITestResult } from "@/modules/logic/function-app/utils/playground/assertions";

type BodyView = "pretty" | "raw" | "preview";

/** Lines of the text that hold the search (all lines when the search is empty). */
const matchingLines = (text: string, search: string) => {
  const needle = search.trim().toLowerCase();
  const lines = text.split("\n").map((line, index) => ({ number: index + 1, line }));
  return needle ? lines.filter((item) => item.line.toLowerCase().includes(needle)) : lines;
};

const isHtml = (headers: Readonly<Record<string, string>>) => (headers["content-type"] ?? "").includes("text/html");

/** The answer body: Pretty (formatted JSON) / Raw / Preview (HTML in a locked frame), with search and copy. */
export const ResponseBody = ({ body, headers }: Readonly<{ body: string; headers: Record<string, string> }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [view, setView] = useState<BodyView>("pretty");
  const [search, setSearch] = useState("");
  const text = view === "pretty" ? prettyJson(body) : body;
  const lines = useMemo(() => matchingLines(text, search), [text, search]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      showSuccessToast({ description: t("PG.COPIED") });
    } catch {
      showErrorToast({ errors: t("PG.COPY_FAILED") });
    }
  };

  return (
    <div className="flex min-w-0 flex-1 flex-col rounded-md border">
      <div className="flex flex-wrap items-center gap-2 border-b px-2 py-1.5">
        <Segmented
          label={t("PG.BODY_VIEW")}
          value={view}
          onChange={setView}
          options={[
            { value: "pretty", label: t("PG.PRETTY") },
            { value: "raw", label: t("PG.RAW") },
            { value: "preview", label: t("PG.PREVIEW") },
          ]}
        />
        <div className="ml-auto flex items-center gap-1 rounded-md border px-2">
          <Search className="h-3.5 w-3.5 text-low-emphasis" aria-hidden="true" />
          <input aria-label={t("PG.SEARCH_BODY")} placeholder={t("PG.SEARCH")} className="h-7 w-32 bg-transparent text-xs outline-hidden" value={search} onChange={(event) => setSearch(event.target.value)} />
        </div>
        <Button size="sm" variant="outline" className="h-7 gap-1 text-xs" onClick={copy}>
          <Copy className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.COPY")}</span>
        </Button>
      </div>
      {view === "preview" && isHtml(headers) ? (
        <iframe title={t("PG.PREVIEW")} sandbox="" srcDoc={body} className="h-64 w-full bg-white" />
      ) : (
        <pre className="max-h-[420px] overflow-auto p-2 font-mono text-xs" aria-label={t("PG.ANSWER_BODY")}>
          {body === "" && <span className="text-medium-emphasis">{t("PG.EMPTY_BODY")}</span>}
          {body !== "" &&
            lines.map((item) => (
              <div key={item.number} className="flex gap-3">
                <span className="w-8 shrink-0 select-none text-right text-low-emphasis">{item.number}</span>
                <span className="whitespace-pre-wrap break-all">{item.line}</span>
              </div>
            ))}
        </pre>
      )}
    </div>
  );
};

/** Pass / fail list of the request's checks. */
export const TestResults = ({ results, onEdit }: Readonly<{ results: ITestResult[]; onEdit: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const passed = results.filter((result) => result.passed).length;
  return (
    <div className="flex w-full flex-col rounded-md border text-sm lg:w-72">
      <div className="flex items-center gap-2 border-b px-3 py-2">
        <span className="font-semibold">{t("PG.TESTS")}</span>
        <span className={cn("rounded-sm px-1.5 text-[11px] font-semibold", passed === results.length ? "bg-green-100 text-green-800" : "bg-red-100 text-red-800")}>
          {t("PG.TESTS_PASSED", { passed, total: results.length })}
        </span>
        <button type="button" className="ml-auto text-xs font-semibold text-primary hover:underline" onClick={onEdit}>
          {t("PG.EDIT")}
        </button>
      </div>
      <ul aria-label={t("PG.TEST_RESULTS")}>
        {results.map((result) => (
          <li key={result.test.id} className="flex items-center gap-2 border-b px-3 py-2 last:border-b-0">
            {result.passed ? <CheckCircle2 className="h-4 w-4 text-success" aria-hidden="true" /> : <XCircle className="h-4 w-4 text-error" aria-hidden="true" />}
            <span className="min-w-0 flex-1 truncate">{testLabel(t, result)}</span>
            <span className={cn("text-xs", result.passed ? "text-success" : "text-error")}>{result.passed ? t("PG.PASSED") : t("PG.FAILED_GOT", { actual: result.actual })}</span>
          </li>
        ))}
      </ul>
    </div>
  );
};

const testLabel = (t: (key: string, options?: Readonly<Record<string, string | number>>) => string, result: ITestResult) => {
  const { kind, path, value } = result.test;
  if (kind === "status") return t("PG.CHECK_STATUS", { value });
  if (kind === "time") return t("PG.CHECK_TIME", { value });
  if (kind === "exists") return t("PG.CHECK_EXISTS", { path });
  return t("PG.CHECK_EQUALS", { path, value });
};
