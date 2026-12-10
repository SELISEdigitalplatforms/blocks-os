import type { ISavedKeyValue, ISavedRequest, ISavedRequestInput } from "@/modules/logic/function-app/types/playground.types";
import { localId, newDraft, normalizeAuthMode, storableDraft, type IKeyValue, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

const toSaved = (rows: readonly IKeyValue[]): ISavedKeyValue[] =>
  rows.filter((row) => row.name.trim() !== "").map((row) => ({ name: row.name.trim(), value: row.value, enabled: row.enabled }));

const fromSaved = (rows: readonly ISavedKeyValue[] | null | undefined): IKeyValue[] =>
  (rows ?? []).map((row) => ({ id: localId("kv"), name: row.name, value: row.value, enabled: row.enabled }));

/** The draft as the server stores it: token, sign-in headers and files left out (the server strips them again). */
export const toSavedInput = (draft: IRequestDraft, name: string, folderId: string | null): ISavedRequestInput => {
  const clean = storableDraft(draft);
  return {
    name: name.trim(),
    folderId,
    kind: clean.kind,
    functionId: clean.functionId,
    method: clean.method,
    path: clean.path,
    params: toSaved(clean.params),
    headers: toSaved(clean.headers),
    bodyMode: clean.bodyMode,
    body: clean.body,
    formFields: toSaved(clean.formFields),
    authMode: clean.authMode,
    actionName: clean.actionName,
    scheduleIndex: clean.scheduleIndex,
    tests: clean.tests.map((test) => ({ kind: test.kind, path: test.path || null, value: test.value || null })),
    settings: clean.settings,
  };
};

/** A saved request opened in a tab (Auth mode kept; the token is typed again). */
export const draftOfSaved = (saved: ISavedRequest): IRequestDraft =>
  newDraft({
    name: saved.name,
    kind: saved.kind,
    functionId: saved.functionId,
    method: saved.method,
    path: saved.path,
    params: fromSaved(saved.params),
    headers: fromSaved(saved.headers),
    bodyMode: saved.bodyMode,
    body: saved.body ?? "",
    formFields: fromSaved(saved.formFields),
    authMode: normalizeAuthMode(saved.authMode),
    actionName: saved.actionName,
    scheduleIndex: saved.scheduleIndex,
    tests: (saved.tests ?? []).map((test) => ({ id: localId("t"), kind: test.kind, path: test.path ?? "", value: test.value ?? "" })),
    settings: saved.settings ?? newDraft().settings,
    savedId: saved.id,
    savedVersion: saved.version,
    folderId: saved.folderId,
  });
