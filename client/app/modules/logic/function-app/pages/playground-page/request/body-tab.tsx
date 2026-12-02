import { useT } from "@seliseblocks/genesis-os";
import { Info, Sparkles } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { prettyJson } from "@/modules/logic/function-app/hooks/use-function-call";
import { CodeArea } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { KeyValueTable } from "@/modules/logic/function-app/pages/playground-page/parts/key-value-table";
import { sampleOf, schemaLines } from "@/modules/logic/function-app/utils/playground/collections";
import { BODY_MODES, hasBody, type BodyMode, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IBodyTabProps {
  draft: IRequestDraft;
  /** The function's input check (JSON Schema), when its settings have one. */
  schema: unknown;
  onChange: (patch: Partial<IRequestDraft>) => void;
}

const MODE_KEY: Record<BodyMode, string> = {
  none: "PG.BODY_NONE",
  json: "PG.BODY_JSON",
  form: "PG.BODY_FORM",
  urlencoded: "PG.BODY_URLENCODED",
  text: "PG.BODY_TEXT",
};

/** "Expected input": the fields the function's input check asks for. */
export const ExpectedInput = ({ schema, functionId }: Readonly<{ schema: unknown; functionId: string | null }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const lines = schemaLines(schema);
  if (lines.length === 0) return null;
  return (
    <aside className="flex w-64 shrink-0 flex-col rounded-md border text-xs" aria-label={t("PG.EXPECTED_INPUT")}>
      <div className="flex items-center gap-1.5 border-b px-3 py-2 font-semibold">
        <Info className="h-3.5 w-3.5" aria-hidden="true" />
        <span>{t("PG.EXPECTED_INPUT")}</span>
      </div>
      <pre className="whitespace-pre-wrap px-3 py-2 font-mono text-primary">{lines.join("\n")}</pre>
      {functionId && <p className="px-3 pb-2 text-low-emphasis">{t("PG.FROM_INPUT_CHECK", { name: functionId })}</p>}
    </aside>
  );
};

const JsonEditor = ({ draft, schema, onChange }: Readonly<IBodyTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex gap-3">
      <div className="flex min-w-0 flex-1 flex-col gap-2">
        <CodeArea label={t("PG.BODY")} value={draft.body} onChange={(body) => onChange({ body })} />
      </div>
      <ExpectedInput schema={schema} functionId={draft.functionId} />
    </div>
  );
};

/** The body: none, JSON (Format, Example, Expected input), form data with files, url-encoded, or raw text. */
export const BodyTab = ({ draft, schema, onChange }: Readonly<IBodyTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!hasBody(draft.method)) return <p className="text-sm text-medium-emphasis">{t("PG.NO_BODY")}</p>;
  const fields = draft.bodyMode === "form" || draft.bodyMode === "urlencoded";
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <RadioGroup className="flex flex-wrap gap-4" value={draft.bodyMode} onValueChange={(value) => onChange({ bodyMode: value as BodyMode })} aria-label={t("PG.BODY_TYPE")}>
          {BODY_MODES.map((mode) => (
            <label key={mode} className="flex items-center gap-1.5 text-xs" htmlFor={`body-${draft.id}-${mode}`}>
              <RadioGroupItem id={`body-${draft.id}-${mode}`} value={mode} />
              <span>{t(MODE_KEY[mode])}</span>
            </label>
          ))}
        </RadioGroup>
        {draft.bodyMode === "json" && (
          <div className="flex gap-2">
            <Button size="sm" variant="outline" className="h-7 gap-1 text-xs" onClick={() => onChange({ body: prettyJson(draft.body) })}>
              <Sparkles className="h-3.5 w-3.5" aria-hidden="true" />
              <span>{t("PG.FORMAT")}</span>
            </Button>
            {schemaLines(schema).length > 0 && (
              <Button size="sm" variant="outline" className="h-7 text-xs" onClick={() => onChange({ body: JSON.stringify(sampleOf(schema), null, 2) })}>
                {t("PG.EXAMPLE")}
              </Button>
            )}
          </div>
        )}
      </div>
      {draft.bodyMode === "json" && <JsonEditor draft={draft} schema={schema} onChange={onChange} />}
      {draft.bodyMode === "text" && <CodeArea label={t("PG.BODY")} value={draft.body} onChange={(body) => onChange({ body })} />}
      {fields && (
        <KeyValueTable label={t("PG.BODY_FIELDS")} rows={draft.formFields} separator="=" allowFiles={draft.bodyMode === "form"} onChange={(formFields) => onChange({ formFields })} />
      )}
    </div>
  );
};
