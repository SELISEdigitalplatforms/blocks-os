import { describe, expect, it } from "vitest";
import { environmentRelativePath, featureForPage, isGroupRedirect } from "./page-features";

describe("featureForPage (Appendix A)", () => {
  it.each([
    ["dashboard", null],
    ["ai-credits", null],
    ["profile", null],
    ["secret-management/secret", "secrets"],
    ["secret-management/my-services", "services"],
    ["secret-management/oidc", "oidc"],
    ["secret-management/oidc/branding", "oidc"],
    ["iam/oidc-template", "oidc"],
    ["secret-management/client-credentials", "client-credentials"],
    ["secret-management/identity-providers", "identity-providers"],
    ["secret-management/sso", "identity-providers"],
    ["secret-management/external-idp", "external-idp"],
    ["secret-management/captcha", "captcha"],
    ["secret-management/api-verification", "api-verification"],
    ["secret-management/mfa", "mfa"],
    ["secret-management/email", "email"],
    ["secret-management/notification", "notification"],
    ["secret-management/notification/new/push", "notification"],
    ["secret-management/actions", "actions"],
    ["secret-management/webhooks", "webhooks"],
    ["secret-management/webhooks/abc", "webhooks"],
    ["secret-management/integration", "integrations"],
    ["iam/settings", "iam-settings"],
    ["iam/user", "users"],
    ["iam/users", "users"],
    ["iam/user-detail/42", "users"],
    ["iam/organization", "organizations"],
    ["iam/organizations", "organizations"],
    ["iam/organization-detail/7", "organizations"],
    ["iam/role", "roles"],
    ["iam/roles", "roles"],
    ["iam/role-detail/admin", "roles"],
    ["iam/permission", "permissions"],
    ["iam/permissions", "permissions"],
    ["iam/permission-detail/x", "permissions"],
    ["api-settings", "permissions"],
    ["iam/data-access", "data-access"],
    ["iam/signup-link-configurations", "signup-links"],
    ["iam/signup-link-activity", "signup-links"],
    ["data-gateway", "data-gateway"],
    ["data-gateway/security", "data-gateway"],
    ["storage", "storage"],
    ["schedule", "schedules"],
    ["workflow/editor/1", "workflows"],
    ["functions", "functions"],
    ["proxy", "proxies"],
    ["services/language", "language"],
    ["services/configure", "language"],
    ["services/extension-guides", "language"],
    ["services/modules", "modules"],
    ["services/glossary", "glossary"],
    ["email-management", "email-management"],
    ["monitor", "monitor"],
    ["lmt/usage", "traces"],
    ["lmt/tracing", "traces"],
    ["lmt/logs", "logs"],
    ["platform-admin/tenants", "tenants"],
    ["platform-admin/banners", "banners"],
    ["secret-management", null],
    ["unknown-page", null],
  ])("%s → %s", (path, feature) => {
    expect(featureForPage(path)).toBe(feature);
  });

  it("compares whole segments, so a longer name is not a prefix match", () => {
    expect(featureForPage("iam/roles-extra")).toBeNull();
    expect(featureForPage("storages")).toBeNull();
  });
});

describe("environmentRelativePath", () => {
  it("returns the part after the environment", () => {
    expect(environmentRelativePath("/app/env-1/iam/roles/", "env-1")).toBe("iam/roles");
    expect(environmentRelativePath("/app/env-1", "env-1")).toBe("");
  });

  it("is null outside the environment", () => {
    expect(environmentRelativePath("/app/env-10/iam", "env-1")).toBeNull();
    expect(environmentRelativePath("/app/console", "env-1")).toBeNull();
  });
});

describe("isGroupRedirect", () => {
  it("knows the four group roots", () => {
    for (const root of ["secret-management", "iam", "lmt", "platform-admin"]) {
      expect(isGroupRedirect(root)).toBe(true);
    }
    expect(isGroupRedirect("iam/roles")).toBe(false);
  });
});
