import { useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PHASE_KEYS } from "@/modules/logic/function-app/constants/phases";
import { ruleSummary } from "@/modules/logic/function-app/components/middleware/rule-summary";
import { AddMiddlewareMenu } from "@/modules/logic/function-app/components/settings-editor/add-middleware-menu";
import { Segments, TagInput } from "@/modules/logic/function-app/components/settings-editor/controls";
import { useMiddlewareOrder } from "@/modules/logic/function-app/components/settings-editor/hooks/use-middleware-order";
import { useWorkspaceChanges } from "@/modules/logic/function-app/components/settings-editor/hooks/use-workspace-changes";
import { MiddlewareOrderList, type IOrderRow } from "@/modules/logic/function-app/components/settings-editor/middleware-order-list";
import { MiddlewareRowMenu } from "@/modules/logic/function-app/components/settings-editor/middleware-row-menu";
import { setMiddlewareUse } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import { mergeShown, newMiddlewareOps } from "@/modules/logic/function-app/components/settings-editor/model/middleware-order";
import type { ISettingsSectionProps } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";
import { openFile, openSettingsTab } from "@/modules/logic/function-app/components/workbench/extensions";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { MIDDLEWARE_PHASES, type IFunctionEntry, type IMiddlewareEntry, type MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import { matchesFunction, phaseList } from "@/modules/logic/function-app/utils/middleware-match";
import { toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import { useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { middlewarePathIn } from "@/modules/logic/function-app/utils/workspace";

const HINT_KEYS: Record<MiddlewarePhase, string> = {
  before: "SETTINGS_TAB.BEFORE_HINT",
  after: "SETTINGS_TAB.AFTER_HINT",
  error: "SETTINGS_TAB.ERROR_HINT",
};

export interface IMiddlewareContext {
  workspace: IWorkingCopy | undefined;
  snapshot: ReadonlyMap<string, string>;
  /** Every middleware of the working copy (deleted ones left out). */
  all: IMiddlewareEntry[];
  functions: IFunctionEntry[];
}

/** The middleware shown in a function's list of one phase: those whose rules match it (skipped ones too, unchecked). */
export const shownFor = (all: readonly IMiddlewareEntry[], fn: IFunctionEntry, phase: MiddlewarePhase) =>
  phaseList(all, phase).filter((entry) => matchesFunction(entry, fn));

/** Middleware: the shared steps that run with this function, per phase, in order; and the function's tags. */
export const MiddlewareSection = ({ functionId, settings, onChange, context }: Readonly<ISettingsSectionProps & { context: IMiddlewareContext }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rules = useFnRules();
  const tagPattern = useMemo(() => new RegExp(rules.label.pattern), [rules.label.pattern]);
  const { workspace, snapshot, all, functions } = context;
  const [phase, setPhase] = useState<MiddlewarePhase>("before");
  const order = useMiddlewareOrder(all, snapshot);
  const changes = useWorkspaceChanges();
  const fn = toFunctionEntry(functionId, settings);
  const shown = shownFor(all, fn, phase);
  const skips = new Set(fn.skipMiddleware);
  const busy = order.isPending || changes.isPending;
  const tagsInUse = [...new Set(functions.flatMap((item) => item.tags))].sort((a, b) => a.localeCompare(b));
  const byName = new Map(all.map((entry) => [entry.name, entry]));

  const rows: IOrderRow[] = shown.map((entry) => ({
    name: entry.name,
    detail: t("SETTINGS_TAB.APPLIES_TO", { text: ruleSummary(entry.match, t) }),
    use: {
      checked: !skips.has(entry.name),
      label: t("SETTINGS_TAB.USE_HERE_NAME", { name: entry.name }),
      onChange: (use) => onChange(setMiddlewareUse(settings, entry.name, use)),
    },
  }));

  const reorderShown = (names: string[]) =>
    order.reorder(
      phase,
      mergeShown(
        phaseList(all, phase).map((entry) => entry.name),
        names,
      ),
    );

  const moveShown = (name: string, delta: -1 | 1) => {
    const names = shown.map((entry) => entry.name);
    const from = names.indexOf(name);
    [names[from], names[from + delta]] = [names[from + delta], names[from]];
    return reorderShown(names);
  };

  const addable = all.filter((entry) => !entry.phases.includes(phase) && matchesFunction(entry, fn)).map((entry) => entry.name);
  const create = async (name: string) => {
    if (await changes.apply(newMiddlewareOps(name, phase, functionId, all))) openFile(middlewarePathIn(undefined, name));
  };

  const counts = Object.fromEntries(MIDDLEWARE_PHASES.map((item) => [item, shownFor(all, fn, item).length])) as Record<MiddlewarePhase, number>;
  const markerKey = phase === "before" ? "SETTINGS_TAB.RUNS_HERE" : "SETTINGS_TAB.RAN_FIRST";

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.MIDDLEWARE")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.MIDDLEWARE_HINT")}</p>
      <Segments
        label={t("SETTINGS_TAB.PHASE")}
        value={phase}
        onChange={setPhase}
        options={MIDDLEWARE_PHASES.map((item) => ({ value: item, label: t(PHASE_KEYS[item]), count: counts[item] }))}
      />
      <div className="se-row justify-between">
        <span className="se-hint">{t(HINT_KEYS[phase])}</span>
        <span className="se-hint">{t("SETTINGS_TAB.USE_HERE")}</span>
      </div>
      <MiddlewareOrderList
        label={t(PHASE_KEYS[phase])}
        rows={rows}
        disabled={busy}
        onReorder={reorderShown}
        pinned={
          phase === "before" && fn.visibility === "private"
            ? { name: t("CONFIG.PLATFORM_AUTH"), detail: t("SETTINGS_TAB.PLATFORM_DETAIL"), checkLabel: t("SETTINGS_TAB.ALWAYS_ON") }
            : undefined
        }
        marker={{ text: t(markerKey, { name: functionId }), at: phase === "before" ? "end" : "start" }}
        menu={(row, index) => (
          <MiddlewareRowMenu
            name={row.name}
            phase={phase}
            isFirst={index === 0}
            isLast={index === rows.length - 1}
            disabled={busy}
            onMove={(delta) => moveShown(row.name, delta)}
            onMoveTo={(to) => {
              const entry = byName.get(row.name);
              if (entry) order.moveTo(entry, phase, to);
            }}
            onOpenFile={() => openFile(middlewarePathIn(workspace, row.name))}
            onOpenSettings={() => openSettingsTab(middlewarePathIn(workspace, row.name))}
          />
        )}
      />
      {rows.length === 0 && <span className="se-hint">{t("SETTINGS_TAB.NO_MIDDLEWARE")}</span>}
      <AddMiddlewareMenu
        existing={addable}
        taken={new Set(all.map((entry) => entry.name))}
        disabled={busy}
        onAdd={(name) => {
          const entry = byName.get(name);
          if (entry) order.addTo(entry, phase);
        }}
        onCreate={create}
      />
      <span className="se-hint">{t("SETTINGS_TAB.ORDER_SHARED")}</span>
      <div className="se-field mt-4">
        <span className="se-label">{t("SETTINGS_TAB.TAGS_TITLE")}</span>
        <span className="se-hint">{t("SETTINGS_TAB.TAGS_HINT")}</span>
        <TagInput
          label={t("SETTINGS_TAB.TAGS_TITLE")}
          values={settings.tags ?? []}
          onChange={(tags) => onChange({ tags })}
          suggestions={tagsInUse}
          pattern={tagPattern}
          max={rules.middleware.maxTags}
          placeholder={t("SETTINGS_TAB.ADD_TAG")}
          removeLabel={(name) => t("TRIGGER.REMOVE", { name })}
        />
      </div>
    </div>
  );
};
