import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Plus, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { prettyJson } from "@/modules/logic/function-app/hooks/use-function-call";
import { bodyToFields, fieldsToBody, type IBodyField } from "@/modules/logic/function-app/utils/playground";

type BodyMode = "form" | "json";

const FormFields = ({ fields, onChange }: Readonly<{ fields: IBodyField[]; onChange: (fields: IBodyField[]) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const update = (id: number, patch: Partial<IBodyField>) => onChange(fields.map((field) => (field.id === id ? { ...field, ...patch } : field)));
  const add = () => onChange([...fields, { id: Math.max(-1, ...fields.map((field) => field.id)) + 1, name: "", value: "" }]);
  return (
    <div className="flex flex-col gap-2">
      {fields.map((field) => (
        <div key={field.id} className="flex items-center gap-2">
          <Input aria-label={t("OS_PAGES.FIELD_NAME")} className="w-40 font-mono text-xs" placeholder={t("OS_PAGES.FIELD_NAME")} value={field.name} onChange={(event) => update(field.id, { name: event.target.value })} />
          <Input aria-label={t("OS_PAGES.FIELD_VALUE")} className="min-w-0 flex-1 font-mono text-xs" placeholder={t("OS_PAGES.FIELD_VALUE")} value={field.value} onChange={(event) => update(field.id, { value: event.target.value })} />
          <Button type="button" variant="ghost" size="icon" aria-label={t("OS_PAGES.REMOVE_FIELD")} onClick={() => onChange(fields.filter((item) => item.id !== field.id))}>
            <X className="h-4 w-4" />
          </Button>
        </div>
      ))}
      <button type="button" className="flex w-fit items-center gap-1 text-xs font-semibold text-primary hover:underline" onClick={add}>
        <Plus className="h-3.5 w-3.5" />
        <span>{t("OS_PAGES.ADD_FIELD")}</span>
      </button>
    </div>
  );
};

interface IBodyEditorProps {
  body: string;
  onChange: (body: string) => void;
}

/** The request body as form fields (flat JSON object) or as JSON text. A body that is not a flat object stays on JSON. */
export const BodyEditor = ({ body, onChange }: Readonly<IBodyEditorProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [mode, setMode] = useState<BodyMode>("json");
  const [fields, setFields] = useState<IBodyField[]>([]);
  const formPossible = bodyToFields(body) !== null;

  const showForm = () => {
    const parsed = bodyToFields(body);
    if (parsed === null) return;
    setFields(parsed);
    setMode("form");
  };
  const changeFields = (next: IBodyField[]) => {
    setFields(next);
    onChange(fieldsToBody(next));
  };
  const modeClass = (active: boolean) => cn("rounded-sm px-2.5 py-1 text-xs font-medium", active ? "bg-background text-foreground shadow-xs" : "text-medium-emphasis disabled:opacity-50");

  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-center justify-between gap-2">
        <span className="text-sm font-semibold">{t("PLAYGROUND.BODY")}</span>
        <div className="inline-flex rounded-md bg-border p-0.5">
          <button type="button" className={modeClass(mode === "form")} aria-pressed={mode === "form"} disabled={!formPossible} onClick={showForm}>
            {t("OS_PAGES.FORM")}
          </button>
          <button type="button" className={modeClass(mode === "json")} aria-pressed={mode === "json"} onClick={() => setMode("json")}>
            {t("OS_PAGES.JSON")}
          </button>
        </div>
      </div>
      {mode === "form" ? (
        <FormFields fields={fields} onChange={changeFields} />
      ) : (
        <div className="flex flex-col gap-2">
          <Textarea aria-label={t("TEST.BODY")} className="min-h-[160px] font-mono text-xs" value={body} onChange={(event) => onChange(event.target.value)} />
          <div>
            <Button size="sm" variant="outline" onClick={() => onChange(prettyJson(body))}>
              {t("TEST.FORMAT")}
            </Button>
          </div>
        </div>
      )}
    </div>
  );
};
