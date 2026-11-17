import { describe, it, expect } from "vitest";
import {
  ALERT_PROVIDERS,
  HttpMethods,
  HTTP_METHODS,
  ScheduleOptions,
  SCHEDULES,
  MONITOR_INTERVAL,
  REVERSE_MONITOR_INTERVAL,
  REQUEST_TIMEOUT,
  REVERSE_REQUEST_TIMEOUT,
  MONITOR_SOURCE_TYPES,
} from "@/modules/monitor/constants/alert.constant";
import { ALERT_ENDPOINTS } from "@/modules/monitor/constants/endpoint.constant";
import { MONITOR_TABS, parseAsMonitorTabKey } from "@/modules/monitor/constants/monitor.constant";

describe("alert.constant", () => {
  it("exposes provider and method enums", () => {
    expect(ALERT_PROVIDERS.health).toBe("health");
    expect(HttpMethods.POST).toBe("2");
    expect(ScheduleOptions.CRON).toBe("2");
    expect(MONITOR_SOURCE_TYPES.BlocksServices).toBe("2");
  });

  it("has label/value option lists", () => {
    expect(HTTP_METHODS).toHaveLength(3);
    expect(HTTP_METHODS.map((m) => m.value)).toContain(HttpMethods.GET);
    expect(SCHEDULES).toHaveLength(3);
  });

  it("keeps interval maps consistent in both directions", () => {
    for (const [step, seconds] of Object.entries(MONITOR_INTERVAL)) {
      expect(REVERSE_MONITOR_INTERVAL[seconds]).toBe(Number(step));
    }
  });

  it("keeps timeout maps consistent in both directions", () => {
    expect(REQUEST_TIMEOUT[3]).toBe(30);
    expect(REVERSE_REQUEST_TIMEOUT[30]).toBe(3);
  });
});

describe("endpoint.constant", () => {
  it("exposes monitor + health endpoints relative to api.monitor", () => {
    expect(ALERT_ENDPOINTS.SAVE_MONITOR).toBe("/Monitor/SaveMonitor");
    expect(ALERT_ENDPOINTS.SAVE_HEALTH).toBe("/Health/SaveHealth");
  });

  it("exposes repo-details and reports endpoints", () => {
    expect(ALERT_ENDPOINTS.GET_REPO_DETAILS).toBe("/Monitor/repo-details");
    expect(ALERT_ENDPOINTS.GET_REPORTS).toBe("/Monitor/reports");
  });

  it("exposes the four Alert recipients endpoints (#256)", () => {
    expect(ALERT_ENDPOINTS.GET_ALERT_RECIPIENTS).toBe("/Monitor/GetAlertRecipients");
    expect(ALERT_ENDPOINTS.GET_ALERT_RECIPIENT_SUGGESTIONS).toBe(
      "/Monitor/GetAlertRecipientSuggestions",
    );
    expect(ALERT_ENDPOINTS.SAVE_ALERT_RECIPIENT).toBe("/Monitor/SaveAlertRecipient");
    expect(ALERT_ENDPOINTS.DELETE_ALERT_RECIPIENT).toBe("/Monitor/DeleteAlertRecipient");
  });
});

describe("monitor.constant parseAsMonitorTabKey", () => {
  it("has the expected tabs", () => {
    expect(Object.keys(MONITOR_TABS)).toEqual(["all", "services"]);
    expect(MONITOR_TABS.services.monitorSourceType).toBe(MONITOR_SOURCE_TYPES.BlocksServices);
  });

  it("parses a known tab key", () => {
    expect(parseAsMonitorTabKey.parse("services")).toBe("services");
  });

  it("falls back to 'all' for an unknown key", () => {
    expect(parseAsMonitorTabKey.parse("bogus")).toBe("all");
  });

  it("serializes a tab key back to its string", () => {
    expect(parseAsMonitorTabKey.serialize("all")).toBe("all");
  });
});
