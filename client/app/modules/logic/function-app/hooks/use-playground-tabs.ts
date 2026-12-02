import { useState } from "react";
import { useSameFunctionHost } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { defaultAuthMode, newDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

const MAX_TABS = 12;

/** Same request already open: the same saved request, or the same function entry that is not saved. */
const sameRequest = (a: IRequestDraft, b: IRequestDraft) => {
  if (a.savedId || b.savedId) return a.savedId === b.savedId;
  return (
    !!a.functionId &&
    a.functionId === b.functionId &&
    a.kind === b.kind &&
    a.method === b.method &&
    a.path === b.path &&
    a.actionName === b.actionName &&
    a.scheduleIndex === b.scheduleIndex
  );
};

/** The open request tabs: which one is active, and which have changes that are not saved. */
export const usePlaygroundTabs = (initial: IRequestDraft | null) => {
  const authMode = defaultAuthMode(useSameFunctionHost());
  const blank = () => newDraft({ authMode });
  const [tabs, setTabs] = useState<IRequestDraft[]>(() => [initial ?? blank()]);
  const [activeId, setActiveId] = useState<string>(() => tabs[0].id);
  const [dirty, setDirty] = useState<ReadonlySet<string>>(new Set());

  const active = tabs.find((tab) => tab.id === activeId) ?? tabs[0];

  const setDirtyFlag = (id: string, value: boolean) =>
    setDirty((current) => {
      const next = new Set(current);
      if (value) next.add(id);
      else next.delete(id);
      return next;
    });

  /** Opens a request in a tab; one that is already open is shown instead. Too many tabs: the oldest clean one closes. */
  const open = (draft: IRequestDraft) => {
    const existing = tabs.find((tab) => sameRequest(tab, draft));
    if (existing) {
      setActiveId(existing.id);
      return existing;
    }
    setTabs((current) => {
      const next = [...current, draft];
      if (next.length <= MAX_TABS) return next;
      const drop = next.find((tab) => !dirty.has(tab.id) && tab.id !== draft.id);
      return drop ? next.filter((tab) => tab.id !== drop.id) : next;
    });
    setActiveId(draft.id);
    return draft;
  };

  const update = (id: string, patch: Partial<IRequestDraft>) => {
    setTabs((current) => current.map((tab) => (tab.id === id ? { ...tab, ...patch } : tab)));
    setDirtyFlag(id, true);
  };

  /** After a save: the tab now points at the saved request and is clean. */
  const markSaved = (id: string, patch: Partial<IRequestDraft>) => {
    setTabs((current) => current.map((tab) => (tab.id === id ? { ...tab, ...patch } : tab)));
    setDirtyFlag(id, false);
  };

  const close = (id: string) => {
    const index = tabs.findIndex((tab) => tab.id === id);
    const rest = tabs.filter((tab) => tab.id !== id);
    const next = rest.length > 0 ? rest : [blank()];
    setTabs(next);
    setDirtyFlag(id, false);
    if (id === activeId) setActiveId(next[Math.max(0, Math.min(index, next.length - 1))].id);
  };

  const add = () => open(blank());

  return { tabs, active, activeId: active.id, dirty, open, update, markSaved, close, add, select: setActiveId };
};
