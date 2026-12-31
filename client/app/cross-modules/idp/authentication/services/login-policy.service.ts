import { http } from "@/lib/http/http-client";
import { API_BASES } from "@/constants/endpoint.constant";
import type {
  IGetTenantLoginPolicyResponse,
  ISaveTenantLoginPolicyResponse,
  ITenantLoginPolicy,
} from "@blocks-idp/authentication/models/login-policy.model";
import {
  toSaveLoginPolicyRequest,
  withEmailOtpDefault,
} from "@blocks-idp/authentication/utils/login-policy.util";

const LOGIN_POLICY_ENDPOINT = `${API_BASES.IAM}/iam/login-policy`;

export class LoginPolicyService {
  async getTenantPolicy(): Promise<IGetTenantLoginPolicyResponse> {
    const response: IGetTenantLoginPolicyResponse = await http.get(
      LOGIN_POLICY_ENDPOINT,
      undefined,
      { absoluteUrl: true },
    );
    if (!response?.loginPolicy) return response;
    return { ...response, loginPolicy: withEmailOtpDefault(response.loginPolicy) };
  }

  saveTenantPolicy(policy: ITenantLoginPolicy): Promise<ISaveTenantLoginPolicyResponse> {
    return http.post(LOGIN_POLICY_ENDPOINT, toSaveLoginPolicyRequest(policy), undefined, {
      absoluteUrl: true,
    });
  }
}

export const loginPolicyService = new LoginPolicyService();
