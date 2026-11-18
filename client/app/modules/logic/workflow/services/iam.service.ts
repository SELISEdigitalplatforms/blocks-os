/* eslint-disable @typescript-eslint/no-explicit-any */
import { externalClient } from "@/lib/http-client";
import {
  IClientConfigResponse,
  IGetOrganizationsPayload,
  IGetOrganizationsResponse,
  IGetPermissionsPayload,
  IGetPermissionsResponse,
  IGetRolesPayload,
  IGetRolesResponse,
  IOrganizationConfig,
} from "@/modules/logic/workflow/models/iam";
import { AUTH_CLIENT_ENDPOINTS, IAM_AUTHORIZATION_ENDPOINTS } from "@/modules/logic/workflow/constants/iam.endpoint.constant";

export class AuthClientsService {
  private readonly IamHttpClient = externalClient("iam");
  getClientCredentials(): Promise<IClientConfigResponse[]> {
    return this.IamHttpClient.get(
      `${AUTH_CLIENT_ENDPOINTS.GET_CLIENT_CREDENTIALS}`
    );
  }
}


export class IamService {
  private readonly IamHttpClient = externalClient("iam");
  getOrganizations(payload: IGetOrganizationsPayload = {}): Promise<IGetOrganizationsResponse> {
    const page = payload.page ?? 0;
    const pageSize = payload.pageSize ?? 50;
    return this.IamHttpClient
      .get(
        `${IAM_AUTHORIZATION_ENDPOINTS.GET_ORGANIZATIONS}?Page=${page}&PageSize=${pageSize}`
      );
  }

  /** The tenant's organization settings (`isMultiOrgEnabled`); the tenant comes from the token. */
  getOrganizationConfig(): Promise<IOrganizationConfig> {
    return this.IamHttpClient.get(
      `${IAM_AUTHORIZATION_ENDPOINTS.GET_ORGANIZATIONS}/config/admin`
    );
  }

  /**
   * Roles, optionally of one organization. IAM honours `organizationId` only for callers in the
   * default organization; it is sent only when it is a non-empty string, so the body is otherwise
   * unchanged.
   */
  getRoles(payload: IGetRolesPayload = {}): Promise<IGetRolesResponse> {
    const body: Record<string, unknown> = {
      page: payload.page ?? 0,
      pageSize: payload.pageSize ?? 100,
      filter: { search: payload.search ?? "" },
      sort: payload.sort ?? { property: "Name", isDescending: false },
    };
    if (typeof payload.organizationId === "string" && payload.organizationId !== "") {
      body.organizationId = payload.organizationId;
    }
    return this.IamHttpClient
      .post(
        `${IAM_AUTHORIZATION_ENDPOINTS.GET_ROLES}`,
        body as any
      );
  }

  getPermissions(payload: IGetPermissionsPayload): Promise<IGetPermissionsResponse> {
    const body = {
      page: payload.page ?? 0,
      pageSize: payload.pageSize ?? 500,
      sort: payload.sort ?? { property: "Name", isDescending: false },
      filter: {
        search: payload.search ?? "",
        isBuiltIn: "",
        resourceGroup: "",
      },
    };
    return this.IamHttpClient
      .post(
        `${IAM_AUTHORIZATION_ENDPOINTS.GET_PERMISSIONS}`,
        body as any
      );
  }
}

export const authClientService = {
  clients: new AuthClientsService(),
};

export const iamService = new IamService();
