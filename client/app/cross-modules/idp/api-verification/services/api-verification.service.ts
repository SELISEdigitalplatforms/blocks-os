import { http } from "@/lib/http/http-client";
import { API_VERIFICATION_ENDPOINTS } from "../constants/api-verification.constant";
import type {
  IApiVerificationItem,
  IApiVerificationList,
  IDeleteApiVerificationRulePayload,
  ISaveApiVerificationRulePayload,
} from "../models/api-verification.model";

export class ApiVerificationService {
  list(): Promise<IApiVerificationList> {
    return http.get<IApiVerificationList>(API_VERIFICATION_ENDPOINTS.LIST);
  }

  save(payload: ISaveApiVerificationRulePayload): Promise<IApiVerificationItem> {
    return http.post<IApiVerificationItem>(API_VERIFICATION_ENDPOINTS.SAVE, payload);
  }

  delete(payload: IDeleteApiVerificationRulePayload): Promise<{ isSuccess: boolean }> {
    return http.post<{ isSuccess: boolean }>(API_VERIFICATION_ENDPOINTS.DELETE, payload);
  }
}

export const apiVerificationService = new ApiVerificationService();
