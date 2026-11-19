import { externalClient } from "@/lib/http-client";

export interface IamClientCredential {
  name: string;
  clientSecret: string;
  accessTokenValidForNumberMinutes?: number;
  roles: string[];
  permissions?: string[];
  isActive: boolean;
  itemId: string;
  createdDate?: string;
  lastUpdatedDate?: string;
}

export const fetchIamClientCredentials = async (): Promise<IamClientCredential[]> => {
  return externalClient("iam").get<IamClientCredential[]>("/api/auth/client-credentials");
};

const normalizeRole = (role: string) => role.toLowerCase().replaceAll("-", "_");

export const hasWpCredentialRole = (credential: IamClientCredential | undefined): boolean => {
  return Boolean(credential?.roles.some((role) => normalizeRole(role) === "wp_user"));
};

export const findWordPressClientCredentials = (
  credentials: IamClientCredential[] | undefined,
): IamClientCredential[] =>
  (credentials ?? [])
    .filter(
      (credential) =>
        credential.name.toLowerCase().includes("wordpress") || hasWpCredentialRole(credential),
    )
    .sort((first, second) => Number(second.isActive) - Number(first.isActive));
