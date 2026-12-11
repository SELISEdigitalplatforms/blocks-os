import { tStatic } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { currentTenant } from "@/modules/logic/function-app/services/fn-service.client";

/**
 * The service names each running instance with a neutral id (`i-` + 10 hex), never the real platform name. The console
 * shows it as "Instance N": numbered in the order this browser session first sees the ids of the selected project, so
 * the same instance has the same number in every panel (pods, charts, events, logs).
 */
const numbersByProject = new Map<string, Map<string, number>>();

const numbersOfProject = (): Map<string, number> => {
  const project = currentTenant();
  let numbers = numbersByProject.get(project);
  if (!numbers) {
    numbers = new Map();
    numbersByProject.set(project, numbers);
  }
  return numbers;
};

/** The number of an instance id (1, 2, …), given on first sight. */
export const instanceNumber = (id: string): number => {
  const numbers = numbersOfProject();
  let found = numbers.get(id);
  if (found === undefined) {
    found = numbers.size + 1;
    numbers.set(id, found);
  }
  return found;
};

/** Numbers the running instances oldest first, so "Instance 1" is the one that runs longest. */
export const rememberInstances = (pods: ReadonlyArray<{ name: string; startedAt?: string }>): void => {
  const oldestFirst = [...pods].sort((a, b) => (a.startedAt ?? "").localeCompare(b.startedAt ?? ""));
  for (const pod of oldestFirst) instanceNumber(pod.name);
};

/** "Instance 2"; empty for an empty id (a line not tied to an instance). */
export const instanceLabel = (id: string | null | undefined): string =>
  id ? tStatic(FUNCTION_APP_MODULE, "DASHBOARD.INSTANCE", { n: instanceNumber(id) }) : "";

/** A pod event as one line: reason and plain text, then the instance it happened on. */
export const podEventText = (event: Readonly<{ reason: string; message: string; pod: string | null }>): string => {
  const text = [event.reason, event.message].filter(Boolean).join(": ");
  return event.pod ? `${text} · ${instanceLabel(event.pod)}` : text;
};

/**
 * Who an audit entry is about, in words: "you" for the signed-in user, "a team member" for anyone else (the entry holds a
 * raw user id, which is never shown), else the instance of a runtime event (the platform's own actions).
 */
export const auditWho = (
  event: Readonly<{ actor: string | null; details: Readonly<Record<string, string>> }>,
  me: string | null = useAuthStore.getState().user?.sub ?? null,
): string => {
  if (!event.actor) return instanceLabel(event.details.instance);
  return tStatic(FUNCTION_APP_MODULE, event.actor === me ? "DASHBOARD.WHO_YOU" : "DASHBOARD.WHO_TEAM_MEMBER");
};
