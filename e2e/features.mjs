/**
 * Blocks OS E2E feature list — edit `enabled` and order here.
 * `npm test` / `npm run test:features` run specs in this array order.
 *
 * Suite order follows the product sidebar (all on Development), then
 * project-settings work that mutates environments:
 *   Overview
 *   → Secrets & Configs (submenu)
 *   → Email Management
 *   → Identity & Access (submenu)
 *   → Logs & Traces (submenu)
 *   → add environment → people invite → start migration
 *
 * Env: E2E_FEATURES=overview,users  or  E2E_FEATURES=all
 */

/** @type {{ id: string, name: string, enabled: boolean, spec: string }[]} */
export const OS_FEATURES = [
  {
    id: "overview",
    name: "Overview — dashboard / domains",
    enabled: true,
    spec: "os/tests/01-overview/overview-flow.spec.ts",
  },
  {
    id: "custom-domains",
    name: "Overview — several custom domains per repository and the domain delete guard (#330)",
    enabled: true,
    spec: "os/tests/01-overview/custom-domains-flow.spec.ts",
  },

  // Secrets & Configs (sidebar submenu order)
  {
    id: "secret",
    name: "Secrets & Configs — Secret",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/01-secret-flow.spec.ts",
  },
  {
    id: "my-services",
    name: "Secrets & Configs — My Services",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/02-my-services-flow.spec.ts",
  },
  {
    id: "oidc",
    name: "Secrets & Configs — OIDC",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/03-oidc-flow.spec.ts",
  },
  {
    id: "oidc-mobile-app",
    name: "Secrets & Configs — OIDC application type (Web / Mobile app, #680)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/14-oidc-mobile-app-680.spec.ts",
  },
  {
    id: "client-credentials",
    name: "Secrets & Configs — Client Credentials",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/04-client-credentials-flow.spec.ts",
  },
  {
    id: "identity-provider",
    name: "Secrets & Configs — Identity Provider",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/05-identity-provider-flow.spec.ts",
  },
  {
    id: "external-idp",
    name: "Secrets & Configs — External IdP",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/06-external-idp-flow.spec.ts",
  },
  {
    id: "captcha",
    name: "Secrets & Configs — Captcha",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/07-captcha-flow.spec.ts",
  },
  {
    id: "mfa",
    name: "Secrets & Configs — MFA",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/08-mfa-flow.spec.ts",
  },
  {
    id: "email-secret",
    name: "Secrets & Configs — Email",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/09-email-flow.spec.ts",
  },
  {
    id: "email-assign-templates",
    name: "Secrets & Configs — Email, assign templates (#734)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/15-assign-templates-734.spec.ts",
  },
  {
    id: "email-project-default",
    name: "Secrets & Configs — Email, project default",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/18-project-default.spec.ts",
  },
  {
    id: "notification",
    name: "Secrets & Configs — Notification",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/10-notification-flow.spec.ts",
  },
  {
    id: "storage",
    name: "Secrets & Configs — Storage",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/11-storage-flow.spec.ts",
  },
  {
    id: "storage-max-file-size",
    name: "Secrets & Configs — Storage max file size 100 MB (#217)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/18-storage-max-file-size-217.spec.ts",
  },
  {
    id: "webhook-details",
    name: "Secrets & Configs — Webhook detail page (#748)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/16-webhook-details-748.spec.ts",
  },
  {
    id: "missing-user-lookup",
    name: "Secrets & Configs — Secret access list with a missing user (#765)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/17-missing-user-lookup-765.spec.ts",
  },

  {
    id: "email-management",
    name: "Email Management",
    enabled: true,
    spec: "os/tests/03-email-management/email-management-flow.spec.ts",
  },
  {
    id: "email-failure-code",
    name: "Email Management — a failed send returns a safe failure code (#373)",
    enabled: true,
    spec: "os/tests/03-email-management/mail-failure-code-373.spec.ts",
  },
  {
    id: "mail-template-subject",
    name: "Email Management — template subject required (#726)",
    enabled: true,
    spec: "os/tests/03-email-management/mail-template-subject-726.spec.ts",
  },
  {
    id: "email-template-copy",
    name: "Email Management — copy a Default template to organizations (#735)",
    enabled: true,
    spec: "os/tests/03-email-management/copy-to-organizations-735.spec.ts",
  },
  {
    id: "email-template-delete-across",
    name: "Email Management — delete a Default template across organizations (#736)",
    enabled: true,
    spec: "os/tests/03-email-management/delete-across-organizations-736.spec.ts",
  },
  {
    id: "email-template-save-rejection",
    name: "Email Management — template save rejections on the edit page (#724)",
    enabled: true,
    spec: "os/tests/03-email-management/template-save-rejection-724.spec.ts",
  },

  // Identity & Access (sidebar submenu order)
  {
    id: "iam-settings",
    name: "Identity & Access — Settings",
    enabled: true,
    spec: "os/tests/04-identity-and-access/01-settings-flow.spec.ts",
  },
  {
    id: "email-domain-sso",
    name: "Secrets & Configs — Email-domain SSO routing, story AC16 (#409)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/19-email-domain-sso-409.spec.ts",
  },
  {
    id: "api-verification",
    name: "Secrets & Configs — API Verification: captcha and MFA per API (#617)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/20-api-verification-617.spec.ts",
  },
  {
    id: "recaptcha-v3-590",
    name: "Secrets & Configs — Captcha: reCAPTCHA v3 settings (#590)",
    enabled: true,
    spec: "os/tests/02-secrets-and-configs/21-recaptcha-v3-590.spec.ts",
  },
  {
    id: "users",
    name: "Identity & Access — Users & Organizations",
    enabled: true,
    spec: "os/tests/04-identity-and-access/02-users-flow.spec.ts",
  },
  {
    id: "users-rows-per-page-233",
    name: "Identity & Access — Users: Rows per page returns to page 1 (#233)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/11-users-rows-per-page-233.spec.ts",
  },
  {
    id: "user-status",
    name: "Identity & Access — User ⋮ menu: deactivate and reactivate (#760)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/09-user-status-actions.spec.ts",
  },
  {
    id: "sign-out-all-589",
    name: "Identity & Access — Sign out all sessions of a person (#589)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/12-sign-out-all-sessions-589.spec.ts",
  },
  {
    id: "email-otp-settings-643",
    name: "Identity & Access — Settings: email code sign-up and sign-in switches (#643)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/13-email-otp-settings.spec.ts",
  },
  {
    // Must stay right after email-otp-settings-643: both change the same two switches, and the
    // suite runs with one worker in this order. Do not run it twice within one hour from one IP.
    id: "email-otp-api-822",
    name: "Identity & Access — Email code (OTP) sign-up and sign-in API on project test (blocks-iam#822)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/14-email-otp-api-822.spec.ts",
  },
  {
    // After email-otp-api-822, which must follow email-otp-settings-643. Every read and save of
    // the login policy is answered in the browser, so nothing is stored (#660, story #646).
    id: "sign-in-methods-650",
    name: "Identity & Access — Sign-in methods card shows what is saved (#650)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/15-sign-in-methods-650.spec.ts",
  },
  {
    id: "organizations",
    name: "Identity & Access — Organizations (merged into users)",
    enabled: false,
    spec: "os/tests/04-identity-and-access/02-users-flow.spec.ts",
  },
  {
    id: "org-membership-notify",
    name: "Identity & Access — Organization membership notify",
    enabled: true,
    spec: "os/tests/04-identity-and-access/08-organization-membership-notify.spec.ts",
  },
  {
    id: "roles",
    name: "Identity & Access — Roles",
    enabled: true,
    spec: "os/tests/04-identity-and-access/04-roles-flow.spec.ts",
  },
  {
    id: "user-role-cap-56",
    name: "Identity & Access — More than 5 roles per user (#56)",
    enabled: true,
    spec: "os/tests/04-identity-and-access/10-user-role-cap-56.spec.ts",
  },
  {
    id: "permissions",
    name: "Identity & Access — Permissions",
    enabled: true,
    spec: "os/tests/04-identity-and-access/05-permissions-flow.spec.ts",
  },
  {
    id: "signup-link-configurations",
    name: "Identity & Access — Signup Link Configurations",
    enabled: true,
    spec: "os/tests/04-identity-and-access/06-signup-link-configurations-617.spec.ts",
  },
  {
    id: "signup-link-activity",
    name: "Identity & Access — Signup Link Activity",
    enabled: true,
    spec: "os/tests/04-identity-and-access/07-signup-link-activity-618.spec.ts",
  },

  // Logs & Traces (sidebar submenu order)
  {
    id: "usage",
    name: "Logs & Traces — Usage",
    enabled: true,
    spec: "os/tests/05-logs-and-traces/01-usage-flow.spec.ts",
  },
  {
    id: "tracing",
    name: "Logs & Traces — Tracing",
    enabled: true,
    spec: "os/tests/05-logs-and-traces/02-tracing-flow.spec.ts",
  },
  {
    id: "logs",
    name: "Logs & Traces — Logs",
    enabled: true,
    spec: "os/tests/05-logs-and-traces/03-logs-flow.spec.ts",
  },

  // Still on Development (project configure, not the product sidebar)
  {
    id: "repositories",
    name: "Project Settings — Repositories",
    enabled: true,
    spec: "os/tests/06-project-settings/01-repositories-flow.spec.ts",
  },
  {
    id: "project-settings",
    name: "Project Settings — Settings",
    enabled: true,
    spec: "os/tests/06-project-settings/02-project-settings-flow.spec.ts",
  },

  // After every Development sidebar flow: add env → people invite → migrate
  {
    id: "environments",
    name: "Project Settings — Add environment",
    enabled: true,
    spec: "os/tests/06-project-settings/03-environments-flow.spec.ts",
  },
  {
    id: "people",
    name: "Project Settings — People invite",
    enabled: true,
    spec: "os/tests/06-project-settings/04-people-flow.spec.ts",
  },
  {
    id: "project-access-api",
    name: "Project Settings — Project access API (#542)",
    enabled: true,
    spec: "os/tests/06-project-settings/07-project-access-api.spec.ts",
  },
  {
    id: "project-access-screen",
    name: "Project Settings — Project access screen and member console (#543)",
    enabled: true,
    spec: "os/tests/06-project-settings/08-project-access-flow.spec.ts",
  },
  {
    id: "project-access-history",
    name: "Project Settings — Access history, confirmation and sensitive actions (#575)",
    enabled: true,
    spec: "os/tests/06-project-settings/09-project-access-history.spec.ts",
  },
  {
    id: "small-fixes-614",
    name: "Project Settings — People search by email, blank project id, long names in dialogs (#614)",
    enabled: true,
    spec: "os/tests/06-project-settings/10-small-fixes-614.spec.ts",
  },
  {
    id: "small-fixes-646",
    name: "Project Settings — People row menu and the field of the search box (#660: #583, #586)",
    enabled: true,
    spec: "os/tests/06-project-settings/11-small-fixes-646.spec.ts",
  },
  {
    id: "migration",
    name: "Project Settings — Start migration",
    enabled: true,
    spec: "os/tests/06-project-settings/05-migration-flow.spec.ts",
  },
  {
    id: "platform-banners",
    name: "Platform Admin — banners",
    enabled: true,
    spec: "os/tests/07-platform-admin/platform-banners.spec.ts",
  },
  {
    id: "platform-banners-display",
    name: "Platform banners — shown in the OS console",
    enabled: true,
    spec: "os/tests/07-platform-admin/platform-banners-display.spec.ts",
  },
  {
    id: "instance-discovery",
    name: "Instance discovery — /.well-known/blocks.json (#394)",
    enabled: true,
    spec: "os/tests/08-instance-discovery/instance-discovery-394.spec.ts",
  },
];

export function resolveEnabledFeatures() {
  const override = process.env.E2E_FEATURES?.trim();

  if (!override || override === "all") {
    return OS_FEATURES.filter((feature) => feature.enabled);
  }

  const ids = override
    .split(",")
    .map((id) => id.trim())
    .filter(Boolean);
  /** @type {typeof OS_FEATURES} */
  const selected = [];

  for (const id of ids) {
    const feature = OS_FEATURES.find((entry) => entry.id === id);
    if (!feature) {
      throw new Error(
        `Unknown E2E feature "${id}". Valid ids: ${OS_FEATURES.map((f) => f.id).join(", ")}`,
      );
    }
    selected.push(feature);
  }

  return selected;
}

/** Spec files in suite order, including login + os-setup so project filters still match. */
export function orderedSuiteSpecs() {
  return [
    "os/tests/auth/login.spec.ts",
    "os/tests/suite/suite.setup.spec.ts",
    ...resolveEnabledFeatures().map((feature) => feature.spec),
  ];
}
