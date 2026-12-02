import { useState } from "react";
import { Check, Filter, ListOrdered, Plus, Rows3, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PHASE_KEYS } from "@/modules/logic/function-app/constants/phases";
import { appliesMode, ruleSummary, type AppliesMode } from "@/modules/logic/function-app/components/middleware/rule-summary";
import { Segments, TagInput } from "@/modules/logic/function-app/components/settings-editor/controls";
import { useMiddlewareOrder } from "@/modules/logic/function-app/components/settings-editor/hooks/use-middleware-order";
import { MiddlewareOrderList } from "@/modules/logic/function-app/components/settings-editor/middleware-order-list";
import { SettingsLayout, type ISettingsMenuItem } from "@/modules/logic/function-app/components/settings-editor/settings-layout";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import {
  MIDDLEWARE_PHASES,
  type IFunctionEntry,
  type IMiddlewareEntry,
  type IMiddlewareMatch,
  type IMiddlewareSettings,
  type MiddlewarePhase,
} from "@/modules/logic/function-app/types/settings.types";
import { matchedFunctions, phaseList } from "@/modules/logic/function-app/utils/middleware-match";

const TAG = /^[A-Za-z0-9_.:-]{1,64}$/;
type Section = "position" | "order" | "applies";

const APPLIES = "SETTINGS_TAB.APPLIES";
const POSITION = "SETTINGS_TAB.POSITION";
const ORDER = "SETTINGS_TAB.ORDER";

const sectionId = (name: string, section: Section) => `se-${name}-${section}`;

type Translate = (key: string, options?: Record<string, string | number>) => string;

const ordinal = (position: number, t: Translate) => t("SETTINGS_TAB.ORDINAL", { count: position });

/** The match after choosing how the middleware picks its functions (the "except" list is kept). */
export const matchForMode = (match: IMiddlewareMatch | undefined, mode: AppliesMode, values: string[]): IMiddlewareMatch => {
  const exclude = match?.functions?.exclude;
  const functions = { ...(mode === "picked" ? { include: values } : {}), ...(exclude?.length ? { exclude } : {}) };
  return { functions, ...(mode === "tags" ? { tags: { any: values } } : {}) };
};

const RunsFor = ({ entry, functions }: Readonly<{ entry: IMiddlewareEntry; functions: IFunctionEntry[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const matched = new Set(matchedFunctions(entry, functions).map((fn) => fn.id));
  return (
    <div className="se-field">
      <span className="se-hint">{t("SETTINGS_TAB.RUNS_FOR", { count: matched.size, total: functions.length })}</span>
      <div className="se-chips">
        {functions.map((fn) => (
          <span key={fn.id} className="se-chip se-mono" data-off={!matched.has(fn.id)}>
            {matched.has(fn.id) ? <Check size={11} aria-hidden /> : <X size={11} aria-hidden />}
            <span>{fn.id}</span>
          </span>
        ))}
      </div>
    </div>
  );
};

interface IAppliesToProps {
  entry: IMiddlewareEntry;
  functions: IFunctionEntry[];
  disabled: boolean;
  onMatch: (match: IMiddlewareMatch) => void;
}

const AppliesTo = ({ entry, functions, disabled, onMatch }: Readonly<IAppliesToProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const saved = appliesMode(entry.match);
  // A mode with nothing picked yet is only local: an empty list would be written as "all functions".
  const [chosen, setChosen] = useState<AppliesMode | null>(null);
  const mode = chosen ?? saved;
  const ids = functions.map((fn) => fn.id);
  const tags = [...new Set(functions.flatMap((fn) => fn.tags))].sort((a, b) => a.localeCompare(b));
  const values = mode === "picked" ? (entry.match?.functions?.include ?? []) : (entry.match?.tags?.any ?? []);
  const modes: { value: AppliesMode; label: string }[] = [
    { value: "all", label: t("SETTINGS_TAB.ALL_FUNCTIONS") },
    { value: "picked", label: t("SETTINGS_TAB.PICKED_FUNCTIONS") },
    { value: "tags", label: t("SETTINGS_TAB.WITH_TAGS") },
  ];

  const pickMode = (next: AppliesMode) => {
    setChosen(next === saved ? null : next);
    if (next === "all") onMatch(matchForMode(entry.match, "all", []));
  };
  const setValues = (next: string[]) => {
    if (next.length === 0) return;
    setChosen(null);
    onMatch(matchForMode(entry.match, mode, next));
  };

  return (
    <>
      <fieldset className="se-row m-0 flex-wrap gap-4 border-0 p-0" aria-label={t(APPLIES)}>
        {modes.map((item) => (
          <label key={item.value} className="se-row">
            <input type="radio" name={`se-applies-${entry.name}`} checked={mode === item.value} disabled={disabled} onChange={() => pickMode(item.value)} />
            <span>{item.label}</span>
          </label>
        ))}
      </fieldset>
      {mode !== "all" && (
        <div className="se-field">
          <span className="se-label">{mode === "picked" ? t("SETTINGS_TAB.FUNCTIONS") : t("SETTINGS_TAB.TAGS")}</span>
          <TagInput
            label={mode === "picked" ? t("SETTINGS_TAB.FUNCTIONS") : t("SETTINGS_TAB.TAGS")}
            values={values}
            onChange={setValues}
            suggestions={mode === "picked" ? ids : tags}
            pattern={mode === "tags" ? TAG : undefined}
            placeholder={mode === "picked" ? t("SETTINGS_TAB.ADD_FUNCTION") : t("SETTINGS_TAB.ADD_TAG")}
            removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
          />
          {values.length === 0 && <span className="se-warn">{t("SETTINGS_TAB.PICK_ONE")}</span>}
        </div>
      )}
      <div className="se-field">
        <span className="se-label">{t("SETTINGS_TAB.EXCEPT")}</span>
        <TagInput
          label={t("SETTINGS_TAB.EXCEPT")}
          values={entry.match?.functions?.exclude ?? []}
          onChange={(exclude) => onMatch({ ...entry.match, functions: { ...entry.match?.functions, exclude } })}
          suggestions={ids}
          placeholder={t("SETTINGS_TAB.ADD_FUNCTION")}
          removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
        />
      </div>
      <RunsFor entry={entry} functions={functions} />
      <p className="se-hint">{t("SETTINGS_TAB.WRITE_IN_CODE")}</p>
    </>
  );
};

/** The settings tab of one middleware: when it runs, its place in the order, and which functions it runs for. */
export const MiddlewareFileSettings = ({ name }: Readonly<{ name: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { snapshot, functions, activeMiddleware } = useAppModel();
  const order = useMiddlewareOrder(activeMiddleware, snapshot);
  const [active, setActive] = useState<Section>("position");
  const [phaseChoice, setPhaseChoice] = useState<MiddlewarePhase | null>(null);
  const entry = activeMiddleware.find((item) => item.name === name);

  if (!entry) return <div className="wb-editor-empty">{t("WORKBENCH.FILE_GONE")}</div>;

  const phase = phaseChoice && entry.phases.includes(phaseChoice) ? phaseChoice : entry.phases[0];
  const list = phaseList(activeMiddleware, phase);
  const position = list.findIndex((item) => item.name === name) + 1;
  const busy = order.isPending;
  const write = (patch: Partial<IMiddlewareSettings>) => {
    const settings: IMiddlewareSettings = { order: entry.order, phases: entry.phases, ...(entry.match ? { match: entry.match } : {}), ...patch };
    return order.write(new Map([[name, settings]]));
  };
  const togglePhase = (item: MiddlewarePhase) => {
    const phases = entry.phases.includes(item) ? entry.phases.filter((p) => p !== item) : MIDDLEWARE_PHASES.filter((p) => p === item || entry.phases.includes(p));
    if (phases.length) write({ phases });
  };

  const tagCount = (entry.match?.tags?.any ?? []).length;
  const items: ISettingsMenuItem[] = [
    { id: "position", label: t(POSITION), icon: Rows3, status: { text: entry.phases.map((p) => t(PHASE_KEYS[p])).join(" · "), tone: "plain" }, keywords: ["phase", "before", "after", "error"] },
    { id: "order", label: t(ORDER), icon: ListOrdered, status: { text: ordinal(position, t), tone: "plain" }, keywords: ["order", "drag"] },
    {
      id: "applies",
      label: t(APPLIES),
      icon: Filter,
      status: { text: tagCount ? t("SETTINGS_TAB.N_TAGS", { count: tagCount }) : ruleSummary(entry.match, t), tone: "plain" },
      keywords: ["tags", "functions", "except"],
    },
  ];
  const select = (id: string) => {
    setActive(id as Section);
    document.getElementById(sectionId(name, id as Section))?.scrollIntoView({ behavior: "smooth", block: "start" });
  };

  return (
    <SettingsLayout name={name} items={items} active={active} onSelect={select}>
      <div className="se-section">
        <h2 className="se-title">{name}</h2>
        <p className="se-subtitle">{t("SETTINGS_TAB.MW_SUBTITLE")}</p>
        <section id={sectionId(name, "position")} className="se-field">
          <span className="se-label">{t(POSITION)}</span>
          <span className="se-hint">{t("SETTINGS_TAB.POSITION_HINT")}</span>
          <div className="se-chips">
            {MIDDLEWARE_PHASES.map((item) => (
              <button key={item} type="button" className="se-chip" aria-pressed={entry.phases.includes(item)} disabled={busy} onClick={() => togglePhase(item)}>
                {entry.phases.includes(item) ? <Check size={12} aria-hidden /> : <Plus size={12} aria-hidden />}
                <span>{t(PHASE_KEYS[item])}</span>
              </button>
            ))}
          </div>
        </section>
        <section id={sectionId(name, "order")} className="se-field mt-2">
          <span className="se-label">{t(ORDER)}</span>
          {entry.phases.length > 1 && (
            <Segments
              label={t(ORDER)}
              value={phase}
              onChange={setPhaseChoice}
              options={entry.phases.map((item) => ({ value: item, label: t(PHASE_KEYS[item]), count: phaseList(activeMiddleware, item).length }))}
            />
          )}
          <MiddlewareOrderList
            label={t(PHASE_KEYS[phase])}
            disabled={busy}
            rows={list.map((item) => ({ name: item.name, detail: ruleSummary(item.match, t), highlight: item.name === name }))}
            onReorder={(names) => order.reorder(phase, names)}
            pinned={phase === "before" ? { name: t("CONFIG.PLATFORM_AUTH"), detail: t("SETTINGS_TAB.ALWAYS_FIRST") } : undefined}
            marker={{ text: t("SETTINGS_TAB.FUNCTION_RUNS"), at: phase === "before" ? "end" : "start" }}
          />
          <span className="se-hint">{t("SETTINGS_TAB.DRAG_HINT", { name })}</span>
        </section>
        <section id={sectionId(name, "applies")} className="se-field mt-2">
          <span className="se-label">{t(APPLIES)}</span>
          <AppliesTo entry={entry} functions={functions} disabled={busy} onMatch={(match) => write({ match })} />
        </section>
      </div>
    </SettingsLayout>
  );
};
