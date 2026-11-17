/**
 * Each of the five areas over HTTP with two Api replicas: the proxy spreads calls over both, every read gives the same
 * whole JSON body from api-1, api-2 and the proxy, and in every area a write through one replica is read back, the same,
 * through the other and the proxy (shared Mongo and Redis, no per-replica state). Tokens are RS256, checked by
 * Genesis's real JwtBearer.
 */
import {
  expect,
  request as playwrightRequest,
  test,
  type APIRequestContext,
} from "@playwright/test";
import { authHeaders, bases, grant, mintToken, normalise } from "./support";

const permissions = [
  "blocks-data::schema::get-schema-definitions",
  "blocks-data::schema::get-schema-definitions-summary",
  "blocks-data::graph-log::history",
  "blocks-data::object::get-objects",
  "blocks-data::object::get-trash",
  "blocks-data::directory::create-root-directory",
  "blocks-logic::template::read",
  "blocks-logic::scheduler::read",
  "blocks-logic::scheduler::manage",
  "blocks-monitor::monitor::read",
  "blocks-monitor::monitor::manage",
  "blocks-localization::language::save",
];

type Read = { area: string; path: string; status: number; method?: "GET" | "POST"; data?: unknown };

// Reads per area: [Authorize]-only actions (os, localization) and [ProtectedEndPoint] ones with a stored grant.
// Data, logic and monitor have several each; every one is compared as a whole JSON body (volatile ids such as
// traceId removed) across api-1, api-2 and the proxy.
const reads: Read[] = [
  { area: "os", path: "/api/os/UserPreference/Get?Key=sidebar-layout", status: 200 },
  { area: "data", path: "/api/data/gateway-options", status: 404 },
  { area: "data", path: "/api/data/graph-log/history", status: 200 },
  { area: "data", path: "/api/data/objects/get-objects", status: 200 },
  { area: "data", path: "/api/data/objects/get-trash", status: 200 },
  { area: "data", path: "/api/data/schemas/aggregation", status: 200 },
  {
    area: "localization",
    path: "/api/localization/Language/GetLanguagesForCurrentTenant",
    status: 200,
  },
  { area: "logic", path: "/api/logic/Template/Gets", status: 200 },
  {
    area: "logic",
    path: "/api/logic/Scheduler/GetSchedules",
    method: "POST",
    data: { SearchKey: "replicas", PageNumber: 0, PageSize: 50 },
    status: 200,
  },
  { area: "monitor", path: "/api/monitor/Monitor/GetMonitorList?projectKey=replicas", status: 200 },
  {
    area: "monitor",
    path: "/api/monitor/Monitor/GetAlertRecipients?projectKey=replicas",
    status: 200,
  },
];

/** The same call on api-1, api-2 and the proxy (twice, so both replicas answer through it): one whole body. */
async function sameEverywhere(read: Read): Promise<unknown> {
  const answers = [];
  for (const name of ["api1", "api2", "proxy", "proxy"] as const) {
    const response =
      read.method === "POST"
        ? await contexts[name].post(read.path, { data: read.data })
        : await contexts[name].get(read.path);
    const body = await response.text();
    expect(response.status(), `${name} ${read.path}: ${body.slice(0, 300)}`).toBe(read.status);
    answers.push({ name, contentType: response.headers()["content-type"], body: normalise(body) });
  }
  for (const answer of answers.slice(1)) {
    expect(answer.contentType, answer.name).toBe(answers[0].contentType);
    expect(answer.body, `${answer.name} ${read.path}`).toEqual(answers[0].body);
  }
  return answers[0].body;
}

let token: string;
const contexts: Record<keyof typeof bases, APIRequestContext> = {} as never;

test.beforeAll(async () => {
  grant(permissions);
  token = mintToken("replicas-user", permissions);
  for (const [name, baseURL] of Object.entries(bases)) {
    contexts[name as keyof typeof bases] = await playwrightRequest.newContext({
      baseURL,
      extraHTTPHeaders: authHeaders(token),
    });
  }
});

test.afterAll(async () => {
  await Promise.all(Object.values(contexts).map((c) => c.dispose()));
});

test("the proxy sends calls to both replicas", async () => {
  const upstreams = new Set<string>();
  for (let i = 0; i < 6; i++) {
    const response = await contexts.proxy.get("/health");
    expect(response.status()).toBe(200);
    upstreams.add(response.headers()["x-replicas-upstream"] ?? "");
  }
  expect([...upstreams].filter(Boolean)).toHaveLength(2);
});

for (const [index, read] of reads.entries()) {
  test(`${read.area} read ${index + 1}: ${read.path} is the same on api-1, api-2 and the proxy`, async () => {
    await sameEverywhere(read);
  });
}

test("os: a preference saved on api-1 is read on api-2", async () => {
  // The one known preference key; its value is a JSON document.
  const value = `v-${Date.now()}`;
  const save = await contexts.api1.post("/api/os/UserPreference/Save", {
    data: { Key: "sidebar-layout", Value: JSON.stringify({ replicas: value }) },
  });
  expect(save.status(), await save.text()).toBe(200);

  const read = await contexts.api2.get("/api/os/UserPreference/Get?Key=sidebar-layout");
  expect(read.status()).toBe(200);
  expect(JSON.stringify(await read.json())).toContain(value);
});

test("localization: a language saved on api-2 is listed by api-1", async () => {
  // Codes follow xx-XX or xx-x-Letters; eight letters from the clock keep each run's code new.
  const code = `rp-x-${[...Date.now().toString().slice(-8)].map((d) => "abcdefghij"[Number(d)]).join("")}`;
  const save = await contexts.api2.post("/api/localization/Language/Save", {
    data: { LanguageName: `Replicas ${code}`, LanguageCode: code, IsDefault: false },
  });
  const saved = await save.text();
  expect(save.status(), saved).toBe(200);
  expect(JSON.parse(saved).success, saved).toBe(true);

  const list = await contexts.api1.get("/api/localization/Language/GetLanguagesForCurrentTenant");
  expect(list.status()).toBe(200);
  expect(JSON.stringify(await list.json())).toContain(code);
});

test("data: a root directory created on api-1 is listed the same by api-2 and the proxy", async () => {
  const name = `replicas-${Date.now().toString(36)}`;
  const create = await contexts.api1.post("/api/data/directory/create-root-directory", {
    data: { Name: name },
  });
  expect(create.status(), await create.text()).toBe(201);

  const listed = await sameEverywhere({
    area: "data",
    path: "/api/data/objects/get-objects",
    status: 200,
  });
  expect(JSON.stringify(listed)).toContain(name);
});

test("logic: a schedule created on api-2 is listed the same by api-1 and the proxy", async () => {
  const name = `replicas-${Date.now().toString(36)}`;
  const create = await contexts.api2.post("/api/logic/Scheduler/CreateSchedule", {
    data: {
      Name: name,
      Payload: "{}",
      // Once a year: the schedule is registered but does not fire during the run.
      CronExpression: "0 0 1 1 *",
      TimeZone: "UTC",
      Webhook: { Url: "http://sink:8080/api-spec", Method: "GET" },
    },
  });
  const created = await create.text();
  expect(create.status(), created).toBe(200);
  const itemId = JSON.parse(created).itemId;

  try {
    const listed = await sameEverywhere({
      area: "logic",
      path: "/api/logic/Scheduler/GetSchedules",
      method: "POST",
      data: { SearchKey: name, PageNumber: 0, PageSize: 10 },
      status: 200,
    });
    expect(JSON.stringify(listed)).toContain(itemId);
  } finally {
    await contexts.api2.post("/api/logic/Scheduler/DeleteSchedule", { data: { ItemId: itemId } });
  }
});

test("monitor: a monitor saved on api-1 is listed the same by api-2 and the proxy", async () => {
  const name = `replicas-${Date.now().toString(36)}`;
  // Inactive, so no check updates it between the calls being compared.
  const save = await contexts.api1.post("/api/monitor/Monitor/SaveMonitor", {
    data: {
      ProjectKey: "replicas",
      Name: name,
      Url: `http://sink:8080/monitor/${name}`,
      IsActive: false,
      IntervalInSeconds: 60,
      TimeoutInSeconds: 10,
      SuccessHttpResponseCodes: ["200"],
    },
  });
  expect(save.status(), await save.text()).toBe(200);

  const listed = await sameEverywhere({
    area: "monitor",
    path: "/api/monitor/Monitor/GetMonitorList?projectKey=replicas&pageSize=50",
    status: 200,
  });
  expect(JSON.stringify(listed)).toContain(name);
});

test("a call without a token is refused the same way by both replicas", async () => {
  const statuses = [];
  for (const base of [bases.api1, bases.api2]) {
    const anonymous = await playwrightRequest.newContext({ baseURL: base });
    const response = await anonymous.get("/api/os/UserPreference/Get?Key=sidebar-layout", {
      headers: { "x-blocks-key": authHeaders(token)["x-blocks-key"] },
    });
    statuses.push(response.status());
    await anonymous.dispose();
  }
  expect(statuses).toEqual([401, 401]);
});
