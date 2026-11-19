import "@/modules/localization/i18n";
import { beforeEach, describe, expect, it, vi } from "vitest";

import {
  fetchIamClientCredentials,
  findWordPressClientCredentials,
  hasWpCredentialRole,
  type IamClientCredential,
} from "./wordpress-plugin.service";

const iam = vi.hoisted(() => ({ get: vi.fn() }));

vi.mock("@/lib/http-client", () => ({
  externalClient: () => iam,
}));

const http = iam;

const credential: IamClientCredential = {
  name: "wordpress-localization",
  clientSecret: "wordpress-secret",
  roles: ["wp_user"],
  isActive: true,
  itemId: "wordpress-client-id",
};

describe("wordpress-plugin.service", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("fetches client credentials from IAM", async () => {
    vi.mocked(http.get).mockResolvedValue([credential]);

    await expect(fetchIamClientCredentials()).resolves.toEqual([credential]);
    expect(http.get).toHaveBeenCalledWith("/api/auth/client-credentials");
  });

  it("returns all WordPress credentials with active credentials first", () => {
    const inactiveCredential = {
      ...credential,
      name: "wordpress-staging",
      isActive: false,
      itemId: "inactive-id",
    };
    const unrelatedCredential = {
      ...credential,
      name: "mobile-app",
      roles: ["mobile_user"],
      itemId: "mobile-id",
    };

    expect(
      findWordPressClientCredentials([inactiveCredential, unrelatedCredential, credential]),
    ).toEqual([credential, inactiveCredential]);
    expect(hasWpCredentialRole(credential)).toBe(true);
  });

  it("accepts the hyphenated WordPress role name", () => {
    expect(hasWpCredentialRole({ ...credential, roles: ["wp-user"] })).toBe(true);
  });
});
