import { API_BASES } from "@/modules/data/constants/endpoint.constant";
import {
  IImportFile,
  ISchemaDataExportPayload,
  ISchemaImportPreviewRequest,
  ISchemaImportPreviewResponse,
} from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { http } from "@/modules/data/lib/http";
import type { IDataImportPayload, IDataImportResponse } from "@/modules/data/data-gateway/models/data-import";
import {
  CONFIGURATION_ENDPOINTS,
  DATA_ACCESS_ENDPOINTS,
  DATA_MANAGE_ENDPOINTS,
  DATA_VALIDATION_ENDPOINTS,
  DATA_VALIDATION_REGEX_ENDPOINTS,
  GATEWAY_ENDPOINTS,
  SCHEMA_CONFIGURATION_ENDPOINTS,
  SCHEMA_ENDPOINTS,
  SCHEMA_INDEX_ENDPOINTS,
} from "@/modules/data/data-gateway/constants/endpoint.constant";
import {
  ICreatePolicyPayload,
  ICreatePolicyResponse,
  ICreateSchemaFieldValidationPayload,
  ICreateSchemaIndexPayload,
  ICreateSchemaPayload,
  ISetFieldDefaultPayload,
  ICreateSchemaResponse,
  IDataServiceConfigurationResponse,
  IDataSourceResponse,
  IDefaultResponse,
  IDeleteMockDataPayload,
  IDeleteMockDataResponse,
  IDeletePolicyPayload,
  IDeletePolicyResponse,
  IDeleteSchemaFieldValidationPayload,
  IDeleteSchemaIndexPayload,
  IGetPolicyResponse,
  IGetReferenceTargetsResponse,
  IGetSchemaDetailsResponse,
  IGetSchemaFieldValidationPayload,
  IGetSchemaFieldValidationResponse,
  IGetSchemaIndexesResponse,
  IGetSchemaListPayload,
  IGetSchemaListResponse,
  IGetUnAdaptedChangeLogsPayload,
  IMockDataResponse,
  ISchemaExportPayload,
  ISchemaExportResponse,
  ISchemaIndexActionResponse,
  ISetDataAccessPayload,
  ISetDataAccessResponse,
  ISchemaRollbackResponse,
  ISchemaVersionHistoryResponse,
  ISetRowColumnPermissionPayload,
  IUnadaptedChangeLogsResponse,
  IUpdatePolicyPayload,
  IUpdateSchemaStructure,
} from "@/modules/data/data-gateway/models/data-service";

class ConfigurationService {
  /** Read the console options from Data itself; never fetch the OS configuration API. */
  async getDataServiceDetails(): Promise<IDataServiceConfigurationResponse> {
    const config = await http.get<Pick<IDataSourceResponse,
      "isCollectionNameEditable" | "collectionNamePattern" | "analyticsConfiguration"
    >>(CONFIGURATION_ENDPOINTS.GET);
    return { isSuccess: true, errors: null, data: config ?? null };
  }

  reloadSchemas(): Promise<IDataServiceConfigurationResponse> {
    const url = `${API_BASES.UDS}/schema-configurations/reload`;
    return http.post(url, {});
  }

  getSchemaVersionHistory(): Promise<ISchemaVersionHistoryResponse> {
    return http.get(SCHEMA_CONFIGURATION_ENDPOINTS.VERSION_HISTORY);
  }

  rollbackSchemaVersion(version: number): Promise<ISchemaRollbackResponse> {
    return http.post(SCHEMA_CONFIGURATION_ENDPOINTS.ROLLBACK, { version });
  }

  getSchemaList(
    payload: IGetSchemaListPayload,
  ): Promise<IGetSchemaListResponse> {
    const url = `${SCHEMA_ENDPOINTS.LIST}?Keyword=${payload.keyword}&PageSize=${payload.pageSize}&PageNo=${payload.pageNo}&SortDescending=${payload.sortDescending}&SortBy=${payload.sortBy}&SchemaType=${payload.schemaType}`;
    return http.get(url);
  }

  /** The target picker's schemas, in two groups of at most 50, searched by name and description on the server. */
  getReferenceTargets(keyword: string, schemaName?: string): Promise<IGetReferenceTargetsResponse> {
    // With a schema name, only that schema: a keyword search returns at most 50 per group and could miss it.
    const params = new URLSearchParams({ keyword, ...(schemaName ? { schemaName } : {}) });
    return http.get(`${SCHEMA_ENDPOINTS.REFERENCE_TARGETS}?${params.toString()}`);
  }

  getSecurityAndPerformanceSchemaList(
    payload: IGetSchemaListPayload,
  ): Promise<IGetSchemaListResponse> {
    const url = `${API_BASES.UDS}/schemas/aggregation?Keyword=${payload.keyword}&PageSize=${payload.pageSize}&PageNo=${payload.pageNo}&SortDescending=${payload.sortDescending}&SortBy=${payload.sortBy}&SchemaType=${payload.schemaType}`;
    return http.get(url);
  }

  getSchemaDetails(
    id: string,
    _projectKey: string,
  ): Promise<IGetSchemaDetailsResponse> {
    const params = new URLSearchParams({ id });
    return http.get(`${API_BASES.UDS}/schemas/get-by-id?${params.toString()}`);
  }

  createSchema(payload: ICreateSchemaPayload): Promise<ICreateSchemaResponse> {
    return http.post(SCHEMA_ENDPOINTS.CREATE_INFO, payload);
  }

  updateSchema(
    payload: ICreateSchemaPayload,
  ): Promise<IDataServiceConfigurationResponse> {
    return http.put(SCHEMA_ENDPOINTS.UPDATE_INFO, payload);
  }

  updateSchemaStructure(
    payload: IUpdateSchemaStructure,
  ): Promise<IDataServiceConfigurationResponse> {
    return http.post(SCHEMA_ENDPOINTS.UPDATE_FIELDS, payload);
  }

  /** Sets or clears (null) one property's default value. */
  setFieldDefault(payload: ISetFieldDefaultPayload): Promise<IDefaultResponse> {
    return http.post(SCHEMA_ENDPOINTS.FIELD_DEFAULT, payload);
  }

  deleteSchema(payload: {
    id: string;
    projectKey: string;
  }): Promise<IDataServiceConfigurationResponse> {
    return http.delete(
      `${SCHEMA_ENDPOINTS.DELETE}?id=${payload.id}`,
    );
  }

  setDataAccess(
    payload: ISetDataAccessPayload,
  ): Promise<ISetDataAccessResponse> {
    return http.post(DATA_ACCESS_ENDPOINTS.MANAGE, payload);
  }

  setRowColumnPermissions(
    payload: ISetRowColumnPermissionPayload,
  ): Promise<ISetDataAccessResponse> {
    return http.post(DATA_ACCESS_ENDPOINTS.SECURITY_CHANGE, payload);
  }

  /**
   * POST arbitrary GraphQL to the data gateway. Optional headers are used for
   * introspection (`x-graphql-playground`) so the gateway can expose the full schema.
   */
  executeGraphQLOperation(
    query: string,
    headers?: Record<string, string>,
  ): Promise<unknown> {
    return http.post(GATEWAY_ENDPOINTS.EXECUTE, { query }, headers);
  }

  getMockData(): Promise<IMockDataResponse> {
    return http.get(`${API_BASES.UDS}/mock-data`);
  }

  deleteMockData(
    payload: IDeleteMockDataPayload,
  ): Promise<IDeleteMockDataResponse> {
    return http.post(DATA_MANAGE_ENDPOINTS.DELETE_MOCK_DATA, payload);
  }

  getPolicy(
    entityName: string,
    _projectKey: string,
  ): Promise<IGetPolicyResponse> {
    const params = new URLSearchParams({
      schemaName: entityName
    });
    return http.get(
      `${API_BASES.UDS}/data-access/policy/get?${params.toString()}`,
    );
  }

  createPolicy(payload: ICreatePolicyPayload): Promise<ICreatePolicyResponse> {
    return http.post<ICreatePolicyResponse>(
      DATA_ACCESS_ENDPOINTS.POLICY_CREATE,
      payload,
    );
  }

  updatePolicy(payload: IUpdatePolicyPayload): Promise<ICreatePolicyResponse> {
    return http.post(DATA_ACCESS_ENDPOINTS.POLICY_UPDATE, payload);
  }

  deletePolicy(payload: IDeletePolicyPayload): Promise<IDeletePolicyResponse> {
    const params = new URLSearchParams({
      itemId: payload.itemId
    });
    const url = `${API_BASES.UDS}/data-access/policy/delete?${params.toString()}`;
    return http.delete(url);
  }

  getUnadaptedChangeLogs(
    _payload: IGetUnAdaptedChangeLogsPayload,
  ): Promise<IUnadaptedChangeLogsResponse> {
    return http.get(
      `${SCHEMA_ENDPOINTS.UNADAPTED_CHANGE_LOGS}`,
    );
  }

  getSchemaFieldValidation(
    payload: IGetSchemaFieldValidationPayload,
  ): Promise<IGetSchemaFieldValidationResponse> {
    const params = new URLSearchParams({
      schemaId: payload.schemaId,
      fieldName: payload.fieldName
    });
    return http.get(
      `${API_BASES.UDS}/data-validations/by-schema-and-field?${params.toString()}`,
    );
  }

  createSchemaFieldValidation(
    payload: ICreateSchemaFieldValidationPayload,
  ): Promise<IDefaultResponse> {
    return http.post(DATA_VALIDATION_ENDPOINTS.CREATE, payload);
  }

  updateSchemaFieldValidation(
    payload: ICreateSchemaFieldValidationPayload,
  ): Promise<IDefaultResponse> {
    return http.put(DATA_VALIDATION_ENDPOINTS.UPDATE, payload);
  }

  exportSchema(payload: ISchemaExportPayload): Promise<ISchemaExportResponse> {
    return http.post(`${API_BASES.UDS}/schema-exchange/export`, payload);
  }

  /** Starts the export of every record of one schema; the file arrives with a `schema-export` notification. */
  exportSchemaData(payload: ISchemaDataExportPayload): Promise<ISchemaExportResponse> {
    return http.post(`${API_BASES.UDS}/schema-exchange/export-data`, payload);
  }

  /** Starts importing the records of an uploaded JSON file; the result arrives with a `data-import` notification. */
  importData(payload: IDataImportPayload): Promise<IDataImportResponse> {
    return http.post(`${API_BASES.UDS}/schema-exchange/import-data`, payload);
  }

  deleteSchemaFieldValidation(
    payload: IDeleteSchemaFieldValidationPayload,
  ): Promise<IDefaultResponse> {
    return http.delete(
      `${DATA_VALIDATION_ENDPOINTS.DELETE}?validationId=${payload.id}`,
    );
  }

  generateRegex(payload: {
    description: string;
  }): Promise<{ pattern: string; errorMessage?: string }> {
    return http.post(DATA_VALIDATION_REGEX_ENDPOINTS.GENERATE_REGEX, payload);
  }

  /** Reviews an uploaded import file against the project; writes nothing. */
  previewSchemaImport = (payload: ISchemaImportPreviewRequest): Promise<ISchemaImportPreviewResponse> =>
    http.post(`${API_BASES.UDS}/schema-exchange/import/preview`, payload);

  importSchemaFile = (payload: IImportFile) => {
    const url = `${API_BASES.UDS}/schema-exchange/import`;
    return http.post(url, payload);
  };

  getSchemaIndexes(
    schemaDefinitionItemId: string,
  ): Promise<IGetSchemaIndexesResponse> {
    const params = new URLSearchParams({ schemaDefinitionItemId });
    return http.get(`${SCHEMA_INDEX_ENDPOINTS.BASE}?${params.toString()}`);
  }

  createSchemaIndex(
    payload: ICreateSchemaIndexPayload,
  ): Promise<ISchemaIndexActionResponse> {
    return http.post(SCHEMA_INDEX_ENDPOINTS.BASE, payload);
  }

  deleteSchemaIndex(
    payload: IDeleteSchemaIndexPayload,
  ): Promise<ISchemaIndexActionResponse> {
    const params = new URLSearchParams({ itemId: payload.itemId });
    return http.delete(`${SCHEMA_INDEX_ENDPOINTS.BASE}?${params.toString()}`);
  }
}

export const configurationService = new ConfigurationService();
