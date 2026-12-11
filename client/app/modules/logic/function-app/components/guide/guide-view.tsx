import { useEffect, useState } from "react";
import { Braces, ChevronDown, ChevronRight, Check, Gauge } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { GUIDE_EXAMPLES_TARGET, GUIDE_LIMITS_TARGET, GUIDE_REFERENCE_TARGET, GUIDE_START_TARGET, GUIDE_TABS } from "@/modules/logic/function-app/components/guide/guide-tabs";
import { useGuideStore } from "@/modules/logic/function-app/components/guide/guide-store";
import { ExampleIcon } from "@/modules/logic/function-app/components/guide/example-icons";
import { openEditor } from "@/modules/logic/function-app/components/workbench/extensions";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { EXAMPLES, searchExamples } from "@/modules/logic/function-app/constants/guide-examples";
import { CTX_GROUPS, itemsOfGroup, searchItems } from "@/modules/logic/function-app/constants/guide-reference";
import { GUIDE_STEPS } from "@/modules/logic/function-app/constants/guide-steps";

const openReference = (itemId: string) => {
  useGuideStore.getState().showItem(itemId);
  openEditor(GUIDE_TABS.REFERENCE, GUIDE_REFERENCE_TARGET);
};

const Section = ({ title, note, open, onToggle }: Readonly<{ title: string; note?: string; open: boolean; onToggle: () => void }>) => {
  const Chevron = open ? ChevronDown : ChevronRight;
  return (
    <button type="button" className="wbx-section" aria-expanded={open} onClick={onToggle}>
      <Chevron className="h-3.5 w-3.5" />
      <span>{title}</span>
      {note && <span className="wbx-section-note">{note}</span>}
    </button>
  );
};

const SearchResults = ({ text }: Readonly<{ text: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const needle = text.trim().toLowerCase();
  const steps = GUIDE_STEPS.filter((step) => `${step.title} ${step.text}`.toLowerCase().includes(needle));
  const items = searchItems(text);
  const examples = searchExamples(text);
  if (steps.length + items.length + examples.length === 0) return <p className="wbx-empty">{t("GUIDE.NO_RESULTS")}</p>;
  return (
    <div className="wbx-scroll">
      {steps.map((step) => (
        <button key={step.id} type="button" className="wbx-item" style={{ paddingLeft: 12 }} onClick={() => openEditor(GUIDE_TABS.START, GUIDE_START_TARGET)}>
          <Check className="h-3.5 w-3.5 shrink-0" />
          <span className="wbx-item-text">{step.title}</span>
        </button>
      ))}
      {items.map((item) => (
        <button key={item.id} type="button" className="wbx-item wbx-mono" style={{ paddingLeft: 12 }} onClick={() => openReference(item.id)}>
          <Braces className="h-3.5 w-3.5 shrink-0" />
          <span className="wbx-item-text">{item.name}</span>
        </button>
      ))}
      {examples.map((example) => {
        return (
          <button key={example.id} type="button" className="wbx-item" style={{ paddingLeft: 12 }} onClick={() => openEditor(GUIDE_TABS.PREVIEW, example.id)}>
            <ExampleIcon category={example.category} className="h-3.5 w-3.5 shrink-0" />
            <span className="wbx-item-text">{example.title}</span>
          </button>
        );
      })}
    </div>
  );
};

/** Guide side bar view: search, the five Get started steps, the ctx reference groups and the examples. */
export const GuideView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const { done, load } = useGuideStore();
  const [text, setText] = useState("");
  const [open, setOpen] = useState({ start: true, reference: true, examples: true });
  useEffect(() => load(userId), [load, userId]);
  const toggle = (key: keyof typeof open) => setOpen((current) => ({ ...current, [key]: !current[key] }));
  const doneCount = GUIDE_STEPS.filter((step) => done.includes(step.id)).length;

  return (
    <div className="wbx-side">
      <div className="wbx-side-search">
        <input type="search" value={text} aria-label={t("GUIDE.SEARCH")} placeholder={t("GUIDE.SEARCH")} onChange={(event) => setText(event.target.value)} />
      </div>
      {text.trim() ? (
        <SearchResults text={text} />
      ) : (
        <div className="wbx-scroll">
          <Section title={t("GUIDE.GET_STARTED")} note={t("GUIDE.STEPS_DONE", { done: doneCount, total: GUIDE_STEPS.length })} open={open.start} onToggle={() => toggle("start")} />
          {open.start &&
            GUIDE_STEPS.map((step) => (
              <button key={step.id} type="button" className="wbx-item" onClick={() => openEditor(GUIDE_TABS.START, GUIDE_START_TARGET)}>
                <span className="wbx-check" data-done={done.includes(step.id)}>
                  <Check className="h-2.5 w-2.5" />
                </span>
                <span className="wbx-item-text">{step.title}</span>
              </button>
            ))}
          <Section title={t("GUIDE.REFERENCE")} note={t("GUIDE.GROUPS", { count: CTX_GROUPS.length })} open={open.reference} onToggle={() => toggle("reference")} />
          {open.reference &&
            CTX_GROUPS.map((group) => (
              <button key={group.id} type="button" className="wbx-item" onClick={() => openReference(itemsOfGroup(group.id)[0].id)}>
                <Braces className="h-3.5 w-3.5 shrink-0" />
                <span className="wbx-item-text">{group.title}</span>
              </button>
            ))}
          {open.reference && (
            <button type="button" className="wbx-item" onClick={() => openEditor(GUIDE_TABS.LIMITS, GUIDE_LIMITS_TARGET)}>
              <Gauge className="h-3.5 w-3.5 shrink-0" />
              <span className="wbx-item-text">{t("LIMITS.GUIDE_TAB")}</span>
            </button>
          )}
          <Section title={t("GUIDE.EXAMPLES")} note={String(EXAMPLES.length)} open={open.examples} onToggle={() => toggle("examples")} />
          {open.examples && (
            <>
              {EXAMPLES.map((example) => {
                return (
                  <button key={example.id} type="button" className="wbx-item" onClick={() => openEditor(GUIDE_TABS.PREVIEW, example.id)}>
                    <ExampleIcon category={example.category} className="h-3.5 w-3.5 shrink-0" />
                    <span className="wbx-item-text">{example.title}</span>
                  </button>
                );
              })}
              <button type="button" className="wbx-item" style={{ paddingLeft: 36 }} onClick={() => openEditor(GUIDE_TABS.EXAMPLES, GUIDE_EXAMPLES_TARGET)}>
                <span className="wbx-link">{t("GUIDE.BROWSE_ALL")}</span>
              </button>
            </>
          )}
        </div>
      )}
    </div>
  );
};
