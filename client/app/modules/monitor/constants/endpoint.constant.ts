// Paths relative to the monitor area client (`api.monitor`, base `/api/monitor`), so each call reaches
// `/api/monitor/<the path the old monitor console called after /api>`.
const MONITOR_SUBPATH = "/Monitor";
const HEALTH_SUBPATH = "/Health";

export const ALERT_ENDPOINTS = {
  // Kebab-case rather than the PascalCase action names used by its siblings: the server route
  // escapes the controller's "[controller]/[action]" template for this one endpoint, matching the
  // documented contract. Server-side route and this constant are each pinned by a test.
  GET_REPOS_LIST: `${MONITOR_SUBPATH}/repos-list`,
  GET_REPO_DETAILS: `${MONITOR_SUBPATH}/repo-details`,
  GET_REPORTS: `${MONITOR_SUBPATH}/reports`,
  SAVE_MONITOR: `${MONITOR_SUBPATH}/SaveMonitor`,
  UPDATE_MONITOR: `${MONITOR_SUBPATH}/UpdateMonitor`,
  DELETE_MONITOR: `${MONITOR_SUBPATH}/DeleteMonitor`,
  GET_MONITOR_LIST: `${MONITOR_SUBPATH}/GetMonitorList`,
  GET_MONITOR_LIST_BY_REPO_ID: `${MONITOR_SUBPATH}/GetMonitorListByRepoId`,
  GET_MONITOR_DETAILS: `${MONITOR_SUBPATH}/GetMonitorDetails`,
  IS_EXTERNAL_SERVICE_CONFIGURED: `${MONITOR_SUBPATH}/IsExternalServiceConfigured`,
  GET_INCIDENT_LIST: `${MONITOR_SUBPATH}/GetIncidentList`,
  GET_MONITOR_BY_ID: `${MONITOR_SUBPATH}/GetMonitorById`,
  GET_MONITOR_RESPONSE_TIME: `${MONITOR_SUBPATH}/GetMonitorResponseTime`,
  GET_MONITOR_DOWN_TIME: `${MONITOR_SUBPATH}/GetMonitorDownTime`,
  EXPORT_UPTIME_REPORT: `${MONITOR_SUBPATH}/ExportUptimeReport`,
  GET_ALERT_RECIPIENTS: `${MONITOR_SUBPATH}/GetAlertRecipients`,
  GET_ALERT_RECIPIENT_SUGGESTIONS: `${MONITOR_SUBPATH}/GetAlertRecipientSuggestions`,
  SAVE_ALERT_RECIPIENT: `${MONITOR_SUBPATH}/SaveAlertRecipient`,
  // POST with the email in the body, so no URL or request log carries an address (#256 Q3).
  DELETE_ALERT_RECIPIENT: `${MONITOR_SUBPATH}/DeleteAlertRecipient`,
  SAVE_HEALTH: `${HEALTH_SUBPATH}/SaveHealth`,
  UPDATE_HEALTH: `${HEALTH_SUBPATH}/UpdateHealth`,
  DELETE_HEALTH: `${HEALTH_SUBPATH}/DeleteHealth`,
} as const;
