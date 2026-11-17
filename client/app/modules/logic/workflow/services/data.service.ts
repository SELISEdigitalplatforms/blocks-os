import {
  IGetSchemaDetailsResponse,
  IGetSchemaListPayload,
  IGetSchemaListResponse,
} from "@/modules/logic/workflow/models/data-service";
import { api } from "@/lib/http-client";
import { SCHEMA_ENDPOINTS } from "@/modules/logic/workflow/constants/data.endpoint.constant";

class DataService {
  private readonly DataHttpClient = api.data;

  getSchemaList(
    payload: IGetSchemaListPayload,
  ): Promise<IGetSchemaListResponse> {
    const url = `${SCHEMA_ENDPOINTS.LIST}?Keyword=${payload.keyword}&PageSize=${payload.pageSize}&PageNo=${payload.pageNo}&SortDescending=${payload.sortDescending}&SortBy=${payload.sortBy}&SchemaType=${payload.schemaType}`;
    return this.DataHttpClient.get(url);
  }

  getSchemaDetails(id: string): Promise<IGetSchemaDetailsResponse> {
    const params = new URLSearchParams({ id });
    const url = `${SCHEMA_ENDPOINTS.DETAILS}?${params.toString()}`;
    return this.DataHttpClient.get(
      url
    );
  }
}

export const dataService = new DataService();
