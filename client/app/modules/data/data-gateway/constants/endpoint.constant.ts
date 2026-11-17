import { API_BASES } from "@/modules/data/constants/endpoint.constant";

// Read-only console options from Data's own root-document reader.
// Configuration editing remains in Blocks OS; no cross-service API calls.
export const CONFIGURATION_ENDPOINTS = {
  GET: `${API_BASES.UDS}/gateway-options`,
} as const;

// ─── Schema configuration (publishing) endpoints ──────────────────────────────

const SCHEMA_CONFIGURATIONS_SUBPATH = "/schema-configurations";

export const SCHEMA_CONFIGURATION_ENDPOINTS = {
  VERSION_HISTORY: `${API_BASES.UDS}${SCHEMA_CONFIGURATIONS_SUBPATH}/history`,
  ROLLBACK: `${API_BASES.UDS}${SCHEMA_CONFIGURATIONS_SUBPATH}/rollback`,
} as const;

// ─── Schema endpoints ─────────────────────────────────────────────────────────

const SCHEMAS_SUBPATH = "/schemas";

export const SCHEMA_ENDPOINTS = {
  LIST: `${API_BASES.UDS}${SCHEMAS_SUBPATH}`,
  DETAILS: `${API_BASES.UDS}${SCHEMAS_SUBPATH}`,
  CREATE_INFO: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/info`,
  UPDATE_INFO: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/info`,
  UPDATE_FIELDS: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/fields`,
  DELETE: `${API_BASES.UDS}${SCHEMAS_SUBPATH}`,
  UNADAPTED_CHANGE_LOGS: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/unadapted-change-logs`,
  /** Every Entity a Reference / Must not exist in rule can point at, the tenant's and the system's. */
  REFERENCE_TARGETS: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/reference-targets`,
  FIELD_DEFAULT: `${API_BASES.BLOCKS_DATA}${SCHEMAS_SUBPATH}/field-default`,
} as const;

// ─── Schema Index endpoints ───────────────────────────────────────────────────
// Served by the backend's dedicated SchemaIndexController (route "schemas/indexes").

export const SCHEMA_INDEX_ENDPOINTS = {
  BASE: `${API_BASES.UDS}${SCHEMAS_SUBPATH}/indexes`,
} as const;

// ─── Data Access endpoints ────────────────────────────────────────────────────

const DATA_ACCESS_SUBPATH = "/data-access";
const POLICY_SUBPATH = "/policy";

export const DATA_ACCESS_ENDPOINTS = {
  MANAGE: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}/manage`,
  SECURITY_CHANGE: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}/security/change`,
  POLICY_GET: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}${POLICY_SUBPATH}`,
  POLICY_CREATE: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}${POLICY_SUBPATH}/create`,
  POLICY_UPDATE: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}${POLICY_SUBPATH}/update`,
  POLICY_DELETE: `${API_BASES.UDS}${DATA_ACCESS_SUBPATH}${POLICY_SUBPATH}`,
} as const;

// ─── Mock Data endpoints ──────────────────────────────────────────────────────

const MOCK_DATA_SUBPATH = "/mock-data";

export const DATA_MANAGE_ENDPOINTS = {
  GET_MOCK_DATA: `${API_BASES.UDS}${MOCK_DATA_SUBPATH}`,
  DELETE_MOCK_DATA: `${API_BASES.UDS}${MOCK_DATA_SUBPATH}/delete`,
} as const;

// ─── Data Validation endpoints ────────────────────────────────────────────────

const DATA_VALIDATIONS_SUBPATH = "/data-validations";

export const DATA_VALIDATION_ENDPOINTS = {
  GET: `${API_BASES.UDS}${DATA_VALIDATIONS_SUBPATH}/by-schema-and-field`,
  CREATE: `${API_BASES.UDS}${DATA_VALIDATIONS_SUBPATH}`,
  UPDATE: `${API_BASES.UDS}${DATA_VALIDATIONS_SUBPATH}`,
  DELETE: `${API_BASES.UDS}${DATA_VALIDATIONS_SUBPATH}`,
  GENERATE_REGEX: `${API_BASES.UDS}${DATA_VALIDATIONS_SUBPATH}/generate-regex`,
} as const;

// ─── Data Validation endpoints ────────────────────────────────────────────────

const VALIDATION_REGEX = "/regex";

export const DATA_VALIDATION_REGEX_ENDPOINTS = {
  GENERATE_REGEX: `${API_BASES.UDS}${VALIDATION_REGEX}/generate-regex`,
} as const;

// ─── Graph log endpoints ──────────────────────────────────────────────────────

const GRAPH_LOG_SUBPATH = "/graph-log";

export const GRAPH_LOG_ENDPOINTS = {
  HISTORY: `${API_BASES.UDS}${GRAPH_LOG_SUBPATH}/history`,
  ANALYTICS: `${API_BASES.UDS}${GRAPH_LOG_SUBPATH}/analytics`,
} as const;

// ─── Gateway & Configuration endpoints ────────────────────────────────────────

const GATEWAY_SUBPATH = "/gateway";

export const GATEWAY_ENDPOINTS = {
  EXECUTE: `${API_BASES.UDS}${GATEWAY_SUBPATH}`,
  RELOAD: `${API_BASES.UDS}`,
  PING: `${API_BASES.UDS}`,
} as const;

// ─── Pipeline endpoints ───────────────────────────────────────────────────────

// DEADCODE 2026-07-29: no references in client or e2e (build pipeline UI was removed); commented pending review
// export const PIPELINE_ENDPOINTS = {
//   INITIATE: `${API_BASES.UDS}/deployment/pipeline`,
// } as const;
