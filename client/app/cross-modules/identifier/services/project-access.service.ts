import { http } from "@/lib/http/http-client";
import {
  PEOPLE_ENDPOINTS,
  PROJECT_ACCESS_ENDPOINTS,
} from "@blocks-identifier/constants/endpoint.constant";
import {
  IAccessHistoryQuery,
  IGetAccessHistoryResponse,
  IGetMyAccessResponse,
  IGetProjectFeaturesResponse,
  ISaveProjectAccessPayload,
  ISaveProjectAccessResponse,
  ISaveAccessPolicyPayload,
  ISaveAccessPolicyResponse,
} from "@blocks-identifier/models/project-access.model";

export class ProjectAccessService {
  /**
   * What the caller may see and do in one project group.
   *
   * Shapes the UI and nothing more — every write is re-checked server-side by the endpoint's
   * own `[ProjectPolicy]`, so a response tampered with in the browser buys nothing.
   */
  getMyAccess(projectGroupId: string): Promise<IGetMyAccessResponse> {
    const query = new URLSearchParams({ ProjectGroupId: projectGroupId });
    return http.get(`${PEOPLE_ENDPOINTS.GET_MY_ACCESS}?${query.toString()}`);
  }

  /** Replaces a member's grants across every one of their rows in the group. Owner only. */
  saveAccessPolicy(payload: ISaveAccessPolicyPayload): Promise<ISaveAccessPolicyResponse> {
    return http.post(PEOPLE_ENDPOINTS.SAVE_ACCESS_POLICY, payload);
  }

  /** What an owner can grant in the project's environments (empty while the check is off). */
  getFeatures(projectGroupId: string): Promise<IGetProjectFeaturesResponse> {
    const query = new URLSearchParams({ projectGroupId });
    return http.get(`${PROJECT_ACCESS_ENDPOINTS.FEATURES}?${query.toString()}`);
  }

  /** Saves what changed for one person: project page grants and/or whole environment lists. */
  saveProjectAccess(payload: ISaveProjectAccessPayload): Promise<ISaveProjectAccessResponse> {
    return http.post(PROJECT_ACCESS_ENDPOINTS.SAVE, payload);
  }

  /** One page of the project's access history, newest first (SPEC38 §6.3). Owner only. */
  getHistory(query: IAccessHistoryQuery): Promise<IGetAccessHistoryResponse> {
    const params = new URLSearchParams({
      projectGroupId: query.projectGroupId,
      page: String(query.page),
      pageSize: String(query.pageSize),
    });
    if (query.userId) params.set("userId", query.userId);
    if (query.search) {
      params.set("search", query.search);
      params.set("searchField", query.searchField ?? "name");
    }
    for (const environment of query.environments ?? []) params.append("environments", environment);
    for (const change of query.changes ?? []) params.append("changes", change);
    return http.get(`${PROJECT_ACCESS_ENDPOINTS.HISTORY}?${params.toString()}`);
  }
}

export const projectAccessService = new ProjectAccessService();
