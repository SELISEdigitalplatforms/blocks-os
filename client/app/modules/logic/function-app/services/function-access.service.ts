import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E } from "@/modules/logic/function-app/constants/function-app.constant";
import type {
  IAccessPage,
  IAccessRole,
  IAccessUser,
  IFunctionAccessPanel,
} from "@/modules/logic/function-app/types/function-access.types";

/** Page size of the role and user searches of the "Who can call" panel (the server allows at most 50). */
export const ACCESS_PAGE_SIZE = 20;

export interface IAccessSearch {
  functionId: string;
  organizationId: string;
  search: string;
  page: number;
}

const accessPath = (functionId: string, suffix = "") => `${E.FUNCTIONS}/${encodeURIComponent(functionId)}/access${suffix}`;

const searchQuery = ({ organizationId, search, page }: IAccessSearch) => {
  const params = new URLSearchParams({ organizationId, page: String(page), pageSize: String(ACCESS_PAGE_SIZE) });
  if (search.trim()) params.set("search", search.trim());
  return `?${params.toString()}`;
};

/** Read-only data of the "Who can call" panel. Roles change through IAM's own API (role assign). */
export const functionAccessService = {
  getPanel: (functionId: string, organizationId: string): Promise<IFunctionAccessPanel> =>
    api.logic.get(`${accessPath(functionId)}?${new URLSearchParams({ organizationId }).toString()}`),
  searchRoles: (query: IAccessSearch): Promise<IAccessPage<IAccessRole>> =>
    api.logic.get(`${accessPath(query.functionId, "/roles")}${searchQuery(query)}`),
  searchUsers: (query: IAccessSearch): Promise<IAccessPage<IAccessUser>> =>
    api.logic.get(`${accessPath(query.functionId, "/users")}${searchQuery(query)}`),
};
