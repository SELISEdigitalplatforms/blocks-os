import { useRef, useState } from "react";
import { rememberPlaygroundCall } from "@/modules/logic/function-app/components/runs-panel/playground-replays";
import { playgroundService, PlaygroundCallFailed, type IPlaygroundAnswer } from "@/modules/logic/function-app/services/playground.service";
import { runTests, type ITestResult } from "@/modules/logic/function-app/utils/playground/assertions";
import { buildCall } from "@/modules/logic/function-app/utils/playground/build-call";
import { withoutSecrets, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { substitute } from "@/modules/logic/function-app/utils/playground/variables";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { abortableDelay, isWakingAnswer, retryAfterSeconds, WAKE_BUDGET_MS } from "@/modules/logic/function-app/utils/playground/wake";

/** The state of the last run of one tab. */
export interface IRunState {
  phase: "sending" | "done" | "failed";
  sentAt: number;
  /** The request as it was sent (to show and to Save as example). */
  request: IRequestDraft;
  answer?: IPlaygroundAnswer;
  /** Text so far of a streamed answer. */
  streamText?: string;
  tests?: ITestResult[];
  /** An Action or schedule run: the request id to follow in the run log. */
  runRequestId?: string;
  /** Why nothing came back (network, stopped, wake time over) or what the server refused. */
  failure?: { reason: PlaygroundCallFailed["reason"] | "refused" | "wake_timeout"; message?: string | null };
  /** When the functions first answered "waking up" (the call is sent again until they are up). */
  wakingSince?: number;
}

export interface IRunnerOptions {
  tenantKey: string;
  values: ReadonlyMap<string, string>;
  /** Called after each finished run (history). */
  onFinished: (state: IRunState) => void;
}

const now = () => Date.now();

const asText = (body: unknown) => (typeof body === "string" ? body : undefined);

/** Sends the requests of the tabs and keeps each tab's last result. One run per tab at a time; Stop aborts it. */
export const usePlaygroundRunner = ({ tenantKey, values, onFinished }: IRunnerOptions) => {
  const [runs, setRuns] = useState<Record<string, IRunState>>({});
  const controllers = useRef(new Map<string, AbortController>());

  const put = (tabId: string, state: IRunState) => setRuns((current) => ({ ...current, [tabId]: state }));
  const patch = (tabId: string, change: Partial<IRunState>) =>
    setRuns((current) => (current[tabId] ? { ...current, [tabId]: { ...current[tabId], ...change } } : current));

  const finish = (tabId: string, state: IRunState) => {
    put(tabId, state);
    onFinished(state);
  };

  const sendHttp = async (draft: IRequestDraft, base: IRunState) => {
    const spec = buildCall(draft, values);
    const controller = new AbortController();
    controllers.current.get(draft.id)?.abort();
    controllers.current.set(draft.id, controller);
    try {
      let answer = await playgroundService.send(spec, tenantKey, { signal: controller.signal, onChunk: (text) => patch(draft.id, { streamText: text }) });
      // Only a "waking" answer (503 FN_WAKING: the call never reached a function) is sent again, so this is safe for POST too.
      let wakeStarted = 0;
      while (isWakingAnswer(answer)) {
        wakeStarted ||= now();
        const waitMs = retryAfterSeconds(answer.headers) * 1000;
        if (now() - wakeStarted + waitMs > WAKE_BUDGET_MS) {
          finish(draft.id, { ...base, phase: "failed", failure: { reason: "wake_timeout" } });
          return;
        }
        patch(draft.id, { wakingSince: wakeStarted });
        await abortableDelay(waitMs, controller.signal);
        answer = await playgroundService.send(spec, tenantKey, { signal: controller.signal, onChunk: (text) => patch(draft.id, { streamText: text }) });
      }
      const tests = runTests(draft.tests, answer);
      if (draft.functionId && answer.requestId) {
        const headers = Object.fromEntries(withoutSecrets(draft.headers).filter((row) => row.enabled).map((row) => [row.name, row.value]));
        rememberPlaygroundCall(answer.requestId, { functionId: draft.functionId, input: { method: spec.method, path: spec.path, body: asText(spec.body), headers } });
      }
      finish(draft.id, { ...base, phase: "done", answer, tests });
    } catch (error) {
      let reason: NonNullable<IRunState["failure"]>["reason"] = "network";
      if (error instanceof PlaygroundCallFailed) reason = error.reason;
      else if (error instanceof DOMException && error.name === "AbortError") reason = "stopped";
      finish(draft.id, { ...base, phase: "failed", failure: { reason } });
    } finally {
      if (controllers.current.get(draft.id) === controller) controllers.current.delete(draft.id);
    }
  };

  const sendInbox = async (draft: IRequestDraft, base: IRunState) => {
    try {
      const functionId = draft.functionId ?? "";
      const answer =
        draft.kind === "action"
          ? await playgroundService.sendAction(functionId, draft.actionName ?? "", substitute(draft.body, values).trim() || "{}")
          : await playgroundService.runSchedule(functionId, draft.scheduleIndex ?? 0);
      finish(draft.id, { ...base, phase: "done", runRequestId: answer.requestId });
    } catch (error) {
      finish(draft.id, { ...base, phase: "failed", failure: { reason: "refused", message: errorInfo(error).message } });
    }
  };

  const run = (draft: IRequestDraft) => {
    const base: IRunState = { phase: "sending", sentAt: now(), request: draft };
    put(draft.id, base);
    return draft.kind === "http" ? sendHttp(draft, base) : sendInbox(draft, base);
  };

  const stop = (tabId: string) => controllers.current.get(tabId)?.abort();

  return { runs, run, stop };
};
