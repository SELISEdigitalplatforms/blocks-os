/**
 * Work that must happen once with two replicas of every worker (design §9.2), read from state, never from logs:
 * - Scheduler.Worker x2: a schedule firing every minute calls its webhook (the sink container, which counts calls) once
 *   per occurrence, claims each occurrence once in `blocks_logic_scheduler.scheduler.occurrences`, writes one
 *   `ScheduleExecutions` row per occurrence, and misses none, over at least 3 occurrences.
 * - Monitor.Worker x2: the Redis leader lease (`blocks:lock:leader:monitor:scheduler`), sampled every 500 ms for over
 *   2 minutes, always has one holder, which never changes while both replicas run; a silent heartbeat raises one
 *   incident in that time, so only that holder ran the health check. Killing the holder hands the lease to a new owner
 *   within 2 x ttl (ttl 15 s).
 *
 * These are wiring checks on the shared stores (one Hangfire Mongo, one Redis): Hangfire alone enqueues an occurrence
 * once, and the incident write is an upsert, so they would not by themselves catch a missing guard. The guards are
 * pinned on real stores by Workers.Tests: HangfireOccurrenceTests (the same occurrence run twice sends once),
 * HangfireScaleOutTests (two Hangfire servers on one Mongo fire each occurrence once) and MonitorLeaderServiceTests
 * (only the leader runs, failover without overlap, nothing runs without Redis).
 * MailBoxSync x2 is not exercised: syncing needs a mailbox configuration and Microsoft Graph access through IAM
 * (Workers.Tests MailBoxSyncLockTests and InboundMailIndexTests cover its lock and its index on real stores).
 */
import {
  expect,
  request as playwrightRequest,
  test,
  type APIRequestContext,
} from "@playwright/test";
import {
  authHeaders,
  bases,
  compose,
  grant,
  hostnames,
  mintToken,
  mongoEval,
  sampleRedisKey,
  sink,
  sinkHits,
  tenantId,
  type LeaseSample,
} from "./support";

const leaseKey = "blocks:lock:leader:monitor:scheduler";
const leaseTtlSeconds = 15;
const run = Date.now().toString(36);
const sinkPath = `/schedule/${run}`;

let api: APIRequestContext;
let scheduleId = "";
let heartbeatName = "";
let createdAt = 0;
let firstSampling: Promise<LeaseSample[]>;

test.describe.configure({ mode: "serial" });

test.beforeAll(async () => {
  const permissions = ["blocks-logic::scheduler::manage", "blocks-monitor::health::manage"];
  grant(permissions);
  api = await playwrightRequest.newContext({
    baseURL: bases.proxy,
    extraHTTPHeaders: authHeaders(mintToken("replicas-concurrency", permissions)),
  });
  createdAt = Date.now();
  firstSampling = sampleRedisKey(leaseKey, 130);

  const schedule = await api.post("/api/logic/Scheduler/CreateSchedule", {
    data: {
      Name: `replicas-${run}`,
      Payload: "{}",
      CronExpression: "* * * * *",
      TimeZone: "UTC",
      Webhook: { Url: `${sink.network}${sinkPath}`, Method: "POST" },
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

const machineOf = (holder: string) => holder.split(":")[0];

test("one monitor leader at a time: the lease, sampled every 500 ms for over 2 minutes, has one holder", async () => {
  const monitors = [...hostnames("monitor-worker-1"), ...hostnames("monitor-worker-2")];
  expect(monitors).toHaveLength(2);

  const samples = await firstSampling;

  expect(samples.length, "about two samples a second for 130 s").toBeGreaterThanOrEqual(230);
  const absent = samples.filter((s) => !s.holder || s.pttlMs <= 0);
  expect(absent, "the lease always held").toEqual([]);
  expect(
    samples.filter((s) => s.pttlMs > leaseTtlSeconds * 1000),
    "never longer than the ttl",
  ).toEqual([]);
  const holders = [...new Set(samples.map((s) => s.holder))];
  expect(holders, "one holder, no hand-over while both replicas run").toHaveLength(1);
  expect(monitors).toContain(machineOf(holders[0]));
  expect(running("monitor-worker"), "both replicas up the whole time").toHaveLength(2);

  // The heartbeat (interval 30 s + grace 5 s) has been silent for over 3 intervals, all of them under that one
  // holder: one "No ping" incident, raised by the one replica that held the lease.
  const configId = mongoEval<string | null>(
    `const c = db.MonitorConfigurations.findOne({ Name: ${JSON.stringify(heartbeatName)} }); return c ? String(c._id ?? c.ItemId) : null`,
  );
  expect(configId, "heartbeat configuration saved").toBeTruthy();
  const incidents = mongoEval<unknown[]>(`return db.MonitorIncidents.find({}).toArray()`).filter(
    (i) => JSON.stringify(i).includes(String(configId)),
  );
  expect(incidents, JSON.stringify(incidents).slice(0, 600)).toHaveLength(1);
});

test("killing the monitor leader hands the lease to a new owner within 2 x ttl", async () => {
  const before = await sampleRedisKey(leaseKey, 1);
  const holder = before[before.length - 1].holder;
  expect(holder).toBeTruthy();
  const leaderService = hostnames("monitor-worker-1").includes(machineOf(holder))
    ? "monitor-worker-1"
    : "monitor-worker-2";

  const sampling = sampleRedisKey(leaseKey, 2 * leaseTtlSeconds + 10);
  const killedAt = Date.now() / 1000;
  compose(["kill", leaderService]);
  try {
    const samples = await sampling;
    const after = samples.filter((s) => s.at >= killedAt);
    const takeover = after.find((s) => s.holder && s.holder !== holder);
    expect(takeover, `a new owner after killing ${leaderService}`).toBeTruthy();
    expect(takeover!.at - killedAt, "takeover within 2 x ttl").toBeLessThanOrEqual(
      2 * leaseTtlSeconds,
    );
    // Once taken over, the dead owner never holds it again; each sample shows a single holder.
    const later = after.filter((s) => s.at >= takeover!.at);
    expect(later.filter((s) => s.holder === holder)).toEqual([]);
  } finally {
    compose(["start", leaderService]);
  }
});

test("a schedule firing every minute calls its webhook once per occurrence, claims each once, misses none", async () => {
  expect(running("scheduler-worker")).toHaveLength(2);
  const claimPrefix = `${scheduleId}-${tenantId}|`;
  type Claim = { _id: string };
  type Fire = { FiredUtc: string };

  let claims: Claim[] = [];
  let hits = await sinkHits(sinkPath);
  const deadline = createdAt + 300_000;
  while (Date.now() < deadline) {
    claims = mongoEval<Claim[]>(
      `return db.getCollection("scheduler.occurrences").find({ _id: { $regex: ${JSON.stringify("^" + claimPrefix.replace("|", "\\|"))} } }, { _id: 1 }).toArray()`,
      "blocks_logic_scheduler",
    );
    hits = await sinkHits(sinkPath);
    if (claims.length >= 4 && hits.length >= 4) break;
    await new Promise((resolve) => setTimeout(resolve, 10_000));
  }

  // Occurrences whose minute is over (the webhook call of the current one may still be under way).
  const now = Date.now() / 1000;
  const occurrences = claims
    .map((c) => Number(c._id.slice(claimPrefix.length)))
    .sort((a, b) => a - b)
    .filter((t) => t + 60 <= now - 5);
  expect(occurrences.length, "at least 3 complete occurrences").toBeGreaterThanOrEqual(3);
  expect(new Set(occurrences).size, "one claim per occurrence").toBe(occurrences.length);
  for (let i = 1; i < occurrences.length; i++) {
    expect(occurrences[i] - occurrences[i - 1], "no occurrence missed").toBe(60);
  }

  const fires = mongoEval<Fire[]>(
    `return db.ScheduleExecutions.find({ ScheduleId: ${JSON.stringify(scheduleId)} }).toArray().map((x) => ({ FiredUtc: x.FiredUtc.toISOString() }))`,
  );
  const inMinute = (iso: string, t: number) => {
    const s = Date.parse(iso) / 1000;
    return s >= t && s < t + 60;
  };
  for (const t of occurrences) {
    const minute = new Date(t * 1000).toISOString();
    expect(
      hits.filter((h) => inMinute(h.at, t)),
      `webhook calls for ${minute}`,
    ).toHaveLength(1);
    expect(
      fires.filter((f) => inMinute(f.FiredUtc, t)),
      `ScheduleExecutions rows for ${minute}`,
    ).toHaveLength(1);
  }
  const first = occurrences[0];
  const last = occurrences[occurrences.length - 1];
  const inWindow = (iso: string) =>
    Date.parse(iso) / 1000 >= first && Date.parse(iso) / 1000 < last + 60;
  expect(
    hits.filter((h) => inWindow(h.at)),
    "no extra webhook calls in the window",
  ).toHaveLength(occurrences.length);
  expect(
    fires.filter((f) => inWindow(f.FiredUtc)),
    "no extra executions in the window",
  ).toHaveLength(occurrences.length);
  expect(running("scheduler-worker"), "both replicas still up").toHaveLength(2);
});
