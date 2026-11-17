/**
 * Work that must happen once even with two replicas of every worker (design §9.2):
 * - Scheduler.Worker x2: a schedule firing every minute is fired once per minute (one ScheduleExecutions row per
 *   occurrence), not once per replica.
 * - Monitor.Worker x2: a heartbeat that never pings raises one "No ping" incident (one MonitorIncidents row), not one
 *   per replica; exactly one replica leads the monitor scheduler and checker.
 * MailBoxSync.Worker x2 is not exercised here: syncing needs a mailbox configuration and Microsoft Graph delegated
 * access through IAM, which a local stack has not got (MailBoxSyncLockTests in Workers.Tests cover its lock).
 */
import {
  expect,
  request as playwrightRequest,
  test,
  type APIRequestContext,
} from "@playwright/test";
import { authHeaders, bases, compose, grant, logs, mintToken, mongoEval } from "./support";

const run = Date.now().toString(36);
let api: APIRequestContext;
let scheduleId = "";
let heartbeatName = "";
let createdAt = 0;

test.beforeAll(async () => {
  const permissions = ["blocks-logic::scheduler::manage", "blocks-monitor::health::manage"];
  grant(permissions);
  api = await playwrightRequest.newContext({
    baseURL: bases.proxy,
    extraHTTPHeaders: authHeaders(mintToken("replicas-concurrency", permissions)),
  });
  createdAt = Date.now();

  const schedule = await api.post("/api/logic/Scheduler/CreateSchedule", {
    data: {
      Name: `replicas-${run}`,
      Payload: "{}",
      CronExpression: "* * * * *",
      TimeZone: "UTC",
      Webhook: { Url: "http://proxy:8080/health", Method: "GET" },
    },
  });
  const scheduleBody = await schedule.text();
  expect(schedule.status(), scheduleBody).toBe(200);
  scheduleId = JSON.parse(scheduleBody).itemId;
  expect(scheduleId, scheduleBody).toBeTruthy();

  heartbeatName = `replicas-heartbeat-${run}`;
  const heartbeat = await api.post("/api/monitor/Health/SaveHealth", {
    data: {
      ProjectKey: "replicas",
      Name: heartbeatName,
      IsActive: true,
      IntervalInSeconds: 30,
      GracePeriodInSeconds: 5,
    },
  });
  expect(heartbeat.status(), await heartbeat.text()).toBe(200);
});

test.afterAll(async () => {
  if (scheduleId)
    await api.post("/api/logic/Scheduler/DeleteSchedule", { data: { ItemId: scheduleId } });
  await api.dispose();
});

function running(service: string): string[] {
  return compose(["ps", "--status", "running", "--format", "{{.Service}}"])
    .split("\n")
    .filter((s) => s.startsWith(service));
}

test("a schedule firing every minute fires once per minute with two scheduler replicas", async () => {
  expect(running("scheduler-worker")).toHaveLength(2);

  type Fire = { FiredUtc: string };
  let fires: Fire[] = [];
  const deadline = createdAt + 270_000;
  while (Date.now() < deadline) {
    fires = mongoEval<Fire[]>(
      `return db.ScheduleExecutions.find({ ScheduleId: ${JSON.stringify(scheduleId)} }).toArray().map((x) => ({ FiredUtc: x.FiredUtc.toISOString() }))`,
    );
    if (fires.length >= 3) break;
    await new Promise((resolve) => setTimeout(resolve, 10_000));
  }

  expect(fires.length, "occurrences recorded").toBeGreaterThanOrEqual(3);
  const perMinute = new Map<string, number>();
  for (const fire of fires) {
    const minute = new Date(fire.FiredUtc).toISOString().slice(0, 16);
    perMinute.set(minute, (perMinute.get(minute) ?? 0) + 1);
  }
  expect(
    [...perMinute.entries()].filter(([, n]) => n > 1),
    "minutes fired more than once",
  ).toEqual([]);
  expect(running("scheduler-worker"), "both replicas still up").toHaveLength(2);
});

test("a silent heartbeat raises one incident with two monitor replicas", async () => {
  expect(running("monitor-worker")).toHaveLength(2);

  // Interval 30 s + grace 5 s: overdue after 35 s. Wait past three intervals so a second checker would have had
  // time to raise its own incident.
  const waitUntil = createdAt + 110_000;
  await new Promise((resolve) => setTimeout(resolve, Math.max(0, waitUntil - Date.now())));

  const configId = mongoEval<string | null>(
    `const c = db.MonitorConfigurations.findOne({ Name: ${JSON.stringify(heartbeatName)} }); return c ? (c._id ?? c.ItemId) : null`,
  );
  expect(configId, "heartbeat configuration saved").toBeTruthy();
  const incidents = mongoEval<unknown[]>(`return db.MonitorIncidents.find({}).toArray()`).filter(
    (i) => JSON.stringify(i).includes(String(configId)),
  );
  expect(incidents, JSON.stringify(incidents).slice(0, 600)).toHaveLength(1);

  // One leader term across both replicas since the stack started (no takeover, no second leader).
  const leading = logs(["monitor-worker-1", "monitor-worker-2"])
    .split("\n")
    .filter((line) => line.includes("Leading the monitor scheduler and health checks"));
  expect(leading, leading.join("\n")).toHaveLength(1);
  expect(running("monitor-worker"), "both replicas still up").toHaveLength(2);
});
