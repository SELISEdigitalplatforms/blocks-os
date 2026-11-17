import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Deliberately does NOT mock the http module: every monitor call must reach the Api at
// /api/monitor/<the path the old monitor console called after /api>, on the console's own origin.
const fetchMock = vi.fn();

const lastCall = () => {
  const [input, init] = fetchMock.mock.calls.at(-1) as [string | URL | Request, RequestInit?];
  const raw = String(input instanceof Request ? input.url : input);
  const method = (input instanceof Request ? input.method : init?.method) ?? "GET";
  const url = new URL(raw, window.location.origin);
  return { url, method: method.toUpperCase(), body: init?.body };
};

const services = async () => {
  const [{ alertsService }, { alertRecipientsService }, { reposService }] = await Promise.all([
    import("@/modules/monitor/services/alerts.service"),
    import("@/modules/monitor/services/alert-recipients.service"),
    import("@/modules/monitor/services/repos.service"),
  ]);
  return { alertsService, alertRecipientsService, reposService };
};

describe("monitor service calls go to /api/monitor/<old path>", () => {
  beforeEach(() => {
    vi.resetModules();
    fetchMock.mockReset();
    fetchMock.mockImplementation(
      async () =>
        new Response(JSON.stringify({}), {
          status: 200,
          headers: { "content-type": "application/json" },
        }),
    );
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  type Case = {
    name: string;
    call: (s: Awaited<ReturnType<typeof services>>) => Promise<unknown>;
    method: "GET" | "POST" | "DELETE";
    path: string;
    query?: Record<string, string>;
  };

  const cases: Case[] = [
    {
      name: "alerts.addSingleMonitor",
      call: (s) => s.alertsService.addSingleMonitor({} as never),
      method: "POST",
      path: "/api/monitor/Monitor/SaveMonitor",
    },
    {
      name: "alerts.updateSingleMonitor",
      call: (s) => s.alertsService.updateSingleMonitor({}),
      method: "POST",
      path: "/api/monitor/Monitor/UpdateMonitor",
    },
    {
      name: "alerts.deleteSingleMonitor",
      call: (s) => s.alertsService.deleteSingleMonitor("m-1"),
      method: "DELETE",
      path: "/api/monitor/Monitor/DeleteMonitor",
      query: { itemId: "m-1" },
    },
    {
      name: "alerts.getReposList",
      call: (s) => s.alertsService.getReposList(),
      method: "GET",
      path: "/api/monitor/Monitor/repos-list",
    },
    {
      name: "alerts.getMonitorList",
      call: (s) => s.alertsService.getMonitorList("p-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorList",
      query: { projectKey: "p-1" },
    },
    {
      name: "alerts.getMonitorListById",
      call: (s) => s.alertsService.getMonitorListById("p-1", "r-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorListByRepoId",
      query: { projectKey: "p-1", repoId: "r-1" },
    },
    {
      name: "alerts.getMonitorDetails",
      call: (s) => s.alertsService.getMonitorDetails("m-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorDetails",
      query: { monitorId: "m-1" },
    },
    {
      name: "alerts.isExternalServiceConfigured",
      call: (s) => s.alertsService.isExternalServiceConfigured("x-1"),
      method: "GET",
      path: "/api/monitor/Monitor/IsExternalServiceConfigured",
      query: { externalServiceId: "x-1" },
    },
    {
      name: "alerts.getHealthMonitorList",
      call: (s) =>
        s.alertsService.getHealthMonitorList({
          projectKey: "p-1",
          pageNumber: 2,
          pageSize: 10,
          monitorSourceType: null,
        } as never),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorList",
      query: { projectKey: "p-1", pageNumber: "2", pageSize: "10" },
    },
    {
      name: "alerts.getAllMonitorIncidentList",
      call: (s) =>
        s.alertsService.getAllMonitorIncidentList({
          monitorId: "m-1",
          pageNumber: 1,
          pageSize: 5,
          sortIsDescending: true,
        } as never),
      method: "GET",
      path: "/api/monitor/Monitor/GetIncidentList",
      query: { monitorId: "m-1", pageNumber: "1", pageSize: "5", sortIsDescending: "true" },
    },
    {
      name: "alerts.getMonitorById",
      call: (s) => s.alertsService.getMonitorById("m-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorById",
      query: { monitorId: "m-1" },
    },
    {
      name: "alerts.GetMonitorResponseTime",
      call: (s) =>
        s.alertsService.GetMonitorResponseTime({ monitorId: "m-1", startTime: "a", endTime: "b" }),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorResponseTime",
      query: { monitorId: "m-1", startTime: "a", endTime: "b" },
    },
    {
      name: "alerts.GetMonitorDownTime",
      call: (s) =>
        s.alertsService.GetMonitorDownTime({ monitorId: "m-1", startTime: "a", endTime: "b" }),
      method: "GET",
      path: "/api/monitor/Monitor/GetMonitorDownTime",
      query: { monitorId: "m-1", startDate: "a", endDate: "b" },
    },
    {
      name: "alerts.exportUptimeReport",
      call: (s) =>
        s.alertsService.exportUptimeReport({ format: "pdf", from: "a", to: "b", monitorId: "m-1" }),
      method: "GET",
      path: "/api/monitor/Monitor/ExportUptimeReport",
      query: { format: "pdf", from: "a", to: "b", monitorId: "m-1" },
    },
    {
      name: "alerts.saveHealth",
      call: (s) => s.alertsService.saveHealth({} as never),
      method: "POST",
      path: "/api/monitor/Health/SaveHealth",
    },
    {
      name: "alerts.updateHealth",
      call: (s) => s.alertsService.updateHealth({}),
      method: "POST",
      path: "/api/monitor/Health/UpdateHealth",
    },
    {
      name: "alerts.deleteHealth",
      call: (s) => s.alertsService.deleteHealth("h-1"),
      method: "DELETE",
      path: "/api/monitor/Health/DeleteHealth",
      query: { itemId: "h-1" },
    },
    {
      name: "alertRecipients.getAlertRecipients",
      call: (s) => s.alertRecipientsService.getAlertRecipients("p-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetAlertRecipients",
      query: { projectKey: "p-1" },
    },
    {
      name: "alertRecipients.getAlertRecipientSuggestions",
      call: (s) => s.alertRecipientsService.getAlertRecipientSuggestions("p-1"),
      method: "GET",
      path: "/api/monitor/Monitor/GetAlertRecipientSuggestions",
      query: { projectKey: "p-1" },
    },
    {
      name: "alertRecipients.saveAlertRecipient",
      call: (s) => s.alertRecipientsService.saveAlertRecipient({} as never),
      method: "POST",
      path: "/api/monitor/Monitor/SaveAlertRecipient",
    },
    {
      name: "alertRecipients.deleteAlertRecipient",
      call: (s) => s.alertRecipientsService.deleteAlertRecipient({} as never),
      method: "POST",
      path: "/api/monitor/Monitor/DeleteAlertRecipient",
    },
    {
      name: "repos.getRepoDetails",
      call: (s) => s.reposService.getRepoDetails("r-1", { pageNumber: 2, pageSize: 3 }),
      method: "GET",
      path: "/api/monitor/Monitor/repo-details",
      query: { repoId: "r-1", pageNumber: "2", pageSize: "3" },
    },
    {
      name: "repos.getReport",
      call: (s) => s.reposService.getReport("b-1", "sast" as never),
      method: "GET",
      path: "/api/monitor/Monitor/reports",
      query: { buildId: "b-1", type: "sast" },
    },
  ];

  it.each(cases)("$name: $method $path", async ({ call, method, path, query }) => {
    await call(await services());

    const { url, method: sent } = lastCall();
    expect(url.origin).toBe(window.location.origin);
    expect(url.pathname).toBe(path);
    expect(sent).toBe(method);
    for (const [key, value] of Object.entries(query ?? {})) {
      expect(url.searchParams.get(key)).toBe(value);
    }
  });

  it("keeps the alert recipient's email in the body, not the URL", async () => {
    const { alertRecipientsService } = await services();
    await alertRecipientsService.deleteAlertRecipient({
      projectKey: "p-1",
      email: "someone@example.test",
    } as never);

    const { url, body } = lastCall();
    expect(url.search).not.toContain("example.test");
    expect(String(body)).toContain("someone@example.test");
  });
});
