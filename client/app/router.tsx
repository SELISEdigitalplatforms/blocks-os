import { AuthResolver, ProtectedGuard, PublicGuard } from "@seliseblocks/genesis-os/guards";
import { ConsoleLayout } from "@seliseblocks/genesis-os/layouts";
import { CallbackPage, ConsolePage, LoginPage, ProfilePage } from "@seliseblocks/genesis-os/pages";
import { createBrowserRouter, matchRoutes, Navigate, Outlet, useLocation } from "react-router";
import { navigationMenus } from "@/constants/navigation-menus";
import { ScopedDashboardRoute } from "@/routes/scoped-dashboard-route";
import { EnvironmentFeatureGuard } from "@/components/feature-access/environment-feature-guard";
import { DeepLinkRedirect } from "@/components/deep-link-redirect/deep-link-redirect";
import { PendingConnectRedirect } from "@/components/pending-connect-redirect/pending-connect-redirect";
import { OrganizationDisabledGate } from "@/components/organization-disabled-gate";
// Temporarily disabled
// import { AIModels } from "./cross-modules/ai/pages/ai-models";
import { EmailConfigurationPage, NewCommunication } from "@/cross-modules/communication/mail";
import { NotificationConfigurationListPage } from "@/cross-modules/communication/notification/components/notification-configuration-list";
import { AiCreditsPage } from "@/cross-modules/ai-credits/pages/ai-credits/ai-credits-page";
import {
  PlatformAdminIndexRedirect,
  PlatformAdminRoute,
} from "@/pages/platform-admin/platform-admin-route";
import { PlatformTenantsPage } from "@/pages/platform-admin/platform-tenants-page";
import { PlatformBannersPage } from "@/pages/platform-admin/banners/platform-banners-page";
import { PlatformBannerEditorPage } from "@/pages/platform-admin/banners/platform-banner-editor-page";
import { SecretList } from "@/cross-modules/secrets/components/secret-list/secret-list";
import { ActionsPage } from "@/cross-modules/actions/pages/actions/actions-page";
import { WebhooksPage } from "@/cross-modules/webhooks/pages/webhooks/webhooks-page";
import { WebhookDetailsPage } from "@/cross-modules/webhooks/pages/webhook-details/webhook-details-page";
// Temporarily disabled
// import { MagicUrls } from "@/cross-modules/utilities/pages/magic-urls/magic-urls";
import ActivatePage from "@/pages/auth/activate-page";
import ConnectPage from "@/pages/connect/connect";
import GitHubCallbackPage from "@/pages/github-callback/github-callback";
import { ClientCredentials } from "@blocks-idp/authentication/components/client-credentials";
import { OIDC } from "@blocks-idp/authentication/components/oidc";
import OidcTemplate from "@blocks-idp/authentication/components/oidc/oidc-template";
import { AuthenticationConfigLayout } from "@blocks-idp/authentication/pages/authentication-config";
import { Certificates } from "@blocks-idp/authentication/pages/authentication-config/general/certificates/certificates";
import { SSO } from "@blocks-idp/authentication/pages/authentication-config/sso";
import { ConfigureCaptcha } from "@blocks-idp/captcha/pages/configure-captcha";
import { ApiVerificationPage } from "@blocks-idp/api-verification/pages/api-verification-page";
import { Organizations } from "@blocks-idp/iam/modules/organization-management";
import { Permissions } from "@blocks-idp/iam/modules/permission-management";
import { Roles } from "@blocks-idp/iam/modules/role-management";
import {
  SignupLinkActivity,
  SignupLinkConfigurations,
} from "@blocks-idp/iam/modules/signup-link-management";
import { Users } from "@blocks-idp/iam/modules/user-management";
import { ConfigureMFA } from "@blocks-idp/mfa/pages/configure-mfa/configure-mfa";
import { IdpSettingsPage } from "@blocks-idp/settings/pages/settings-page";
import { CreateProjectWrapper } from "@/pages/create-project/create-project";
import { EnvironmentMigrationPage, EnvironmentsPage } from "@/pages/environments/environments";
import { InvitationConfirmPage } from "@/pages/invitation/invitation-confirm-page";
import { InvitationResultPage } from "@/pages/invitation/invitation-result-page";
import { LogsRoute } from "@/pages/lmt/logs";
import { LmtServiceLogTraceRoute } from "@/pages/lmt/service-log-trace";
import { LmtServiceLogsRoute } from "@/pages/lmt/service-logs";
import { LmtTraceDetailRoute } from "@/pages/lmt/trace-detail";
import { TracingRoute } from "@/pages/lmt/tracing";
import { UsageRoute } from "@/pages/lmt/usage";
import { PeopleManagement } from "@/pages/people/people-management";
import { PersonDetailPage } from "@/pages/people/person-detail-page";
import { RepositoriesPage } from "@/pages/repositories/repositories";
import { SettingsPage } from "@/pages/settings/settings";
import { SubscriptionUsagePage } from "@/pages/subscription-usage/subscription-usage-page";
import { CurrentProjectSubscriptionUsage } from "@/pages/subscription-usage/current-project-subscription-usage";
import { BillingCheckoutPage } from "@/pages/billing-checkout/billing-checkout-page";
// Temporarily disabled
// import AiModelSelectedRoute from "@/pages/dashboard/ai-model-selected";
import ApiSettingsPage from "@/pages/api-settings/api-settings";
import IamAddPermissionPage from "@/pages/permission/iam-add-permission";
import IamOrgDetailPage from "@/pages/organization/iam-org-detail";
import IamPermissionDetailPage from "@/pages/permission/iam-permission-detail";
import IamRoleDetailPage from "@/pages/role/iam-role-detail";
import IamUserDetailPage from "@/pages/user/iam-user-detail";
import LmtTraceDetailsRedirect from "@/pages/lmt/lmt-trace-details";
// Temporarily disabled
// import MagicUrlDetailsPage from "@/pages/dashboard/magic-url-details";
import LmtLayout from "@/layouts/lmt/lmt-layout";
import { DashboardOverview } from "@/pages/dashboard/dashboard-overview";
import IntegrationPage from "@/pages/integration/integration";
import MyServicesPage from "@/pages/my-services/my-services";
import OidcBrandingPage from "@/pages/auth/oidc/oidc-branding";
import SecretManagementLayout from "@/pages/secret-management/secret-management";
import { ProjectOverviewRoute } from "@/routes/project-overview/project-overview-route";
import { OIDC_BRANDING_ROUTE_PATH } from "@/routes/oidc-branding-route";
import {
  OIDC_CLIENT_ROUTE_PATH,
  OidcClientPage,
} from "@blocks-idp/authentication/components/oidc-client-page";
import { IdentityProviderPage } from "@blocks-idp/authentication/components/identity-provider/identity-provider";
import { EmailPage } from "@/pages/email-management/email";
import { EmailCommunicationDetailsPage } from "@/pages/email-management/email-communication-details";
import { EmailTemplateEditPage } from "@/pages/email-management/email-template-edit";
import { EmailUsageDetailsPage } from "@/pages/email-management/email-usage-details";
import { EmailManagementLayout } from "@/layouts/email-management/email-management-layout";
import { DataAccessPage } from "@blocks-idp/data-access/data-access-page";
import { routes as localizationRoutes } from "@/modules/localization/routes";
import { routes as monitorRoutes } from "@/modules/monitor/routes";
import { routes as dataRoutes } from "@/modules/data/routes";
import { routes as logicRoutes } from "@/modules/logic/routes";
import { GoRoute } from "@/shell/go-route";

const redirectPaths: Record<string, string> = {
  "/app/iam/user-detail/*": "/app/iam/users",
  "/app/iam/role-detail/*": "/app/iam/roles",
  "/app/iam/organization-detail/*": "/app/iam/organizations",
  "/app/iam/permission-detail/*": "/app/iam/permissions",
};

// Legacy /app/:itemId/idp/* paths (bookmarks, cross-app deep links) forward to /app/:itemId/iam/*.
function LegacyIdpRedirect() {
  const location = useLocation();
  const target = location.pathname.replace(/\/idp(\/|$)/, "/iam$1") + location.search;
  return <Navigate to={target} replace />;
}

// Read at render time, after `router` below is initialised. The catch-all `*` is not a route.
const isAppRoute = (pathname: string): boolean => {
  const matches = matchRoutes(router.routes, pathname);
  return !!matches && matches[matches.length - 1].route.path !== "*";
};

export const router = createBrowserRouter([
  // ── Public invitation accept flow (no auth guard) ──
  { path: "/invitation", element: <InvitationConfirmPage /> },
  { path: "/invitation/result", element: <InvitationResultPage /> },
  { path: "/activate", element: <ActivatePage /> },

  {
    element: <Outlet />,
    children: [
      // Login callback outside AuthResolver (handled by blocks-kit)
      {
        path: "/login/callback",
        element: <CallbackPage />,
      },

      {
        element: (
          <AuthResolver>
            <Outlet />
          </AuthResolver>
        ),
        children: [
          // public
          {
            element: (
              <PublicGuard>
                <Outlet />
              </PublicGuard>
            ),
            // children: [{ path: "/login", element: <LoginPage /> }],
            children: [{ path: "/login", element: <LoginPage /> }],
          },

          // ── "Connect with Blocks" (linked from a CMS) ──
          // A sibling of the PublicGuard block, not under /app: the visitor may be logged
          // out, and ConsoleLayout's ImpersonationTerminator must not run before Approve.
          { path: "/connect", element: <ConnectPage /> },

          // ── Billing's hosted checkout (Billing:Payments:Pages:Checkout = <console>/billing/checkout/{id}#k={key}) ──
          // Outside /app: the session's key (in the fragment, then kept for the tab) is its credential, and a login
          // redirect must not drop the fragment. Also where the payment provider sends the customer back.
          { path: "/billing/checkout/:id", element: <BillingCheckoutPage /> },

          // protected
          {
            path: "/app",
            element: (
              <ProtectedGuard>
                {/* After login (direct or activation → login), a pending /connect request
                    resumes from here; no-op without one. */}
                <PendingConnectRedirect />
                {/* A user whose organizations are all disabled sees a message instead. */}
                <OrganizationDisabledGate>
                  <Outlet />
                </OrganizationDisabledGate>
              </ProtectedGuard>
            ),
            children: [
              {
                index: true,
                element: <Navigate to="console" replace />,
              },
              // ── Old console URLs: /app/go/<area>/<itemId>/<rest> forwards to the merged console's path ──
              { path: "go/:area/:itemId/*", element: <GoRoute /> },
              // ── Console pages (profile, console, create-project, etc.) ──
              {
                element: (
                  <ConsoleLayout>
                    <Outlet />
                  </ConsoleLayout>
                ),
                children: [
                  { path: "profile", element: <ProfilePage /> },
                  {
                    path: "console",
                    element: <ConsolePage canCreateProject />,
                  },
                  {
                    path: "create-project",
                    element: <CreateProjectWrapper />,
                  },
                  {
                    path: "data-migration",
                    element: <EnvironmentMigrationPage />,
                  },
                  { path: "callback", element: <GitHubCallbackPage /> },
                ],
              },

              // The Subscription & usage page of the selected project: where "Upgrade plan" links land without a project id.
              { path: "project/subscription-usage", element: <CurrentProjectSubscriptionUsage /> },

              // ── Project overview layout ──
              {
                path: "project/:tenantGroupId",
                element: (
                  <ProjectOverviewRoute
                    redirectPaths={redirectPaths}
                    navigationMenus={navigationMenus}
                  />
                ),
                children: [
                  {
                    index: true,
                    element: <Navigate to="environments" replace />,
                  },
                  {
                    path: "environments",
                    element: <EnvironmentsPage />,
                  },
                  {
                    path: "people",
                    element: <PeopleManagement />,
                  },
                  {
                    path: "people/:id",
                    element: <PersonDetailPage />,
                  },
                  {
                    path: "repositories",
                    element: <RepositoriesPage />,
                  },
                  {
                    path: "settings",
                    element: <SettingsPage />,
                  },
                  {
                    path: "subscription-usage",
                    element: <SubscriptionUsagePage />,
                  },
                ],
              },

              // ── Dashboard layout (impersonated routes, scoped by :itemId) ──
              {
                path: ":itemId",
                element: (
                  <ScopedDashboardRoute
                    redirectPaths={redirectPaths}
                    navigationMenus={navigationMenus}
                  />
                ),
                children: [
                  {
                    element: <EnvironmentFeatureGuard />,
                    children: [
                      {
                        index: true,
                        element: <Navigate to="dashboard" replace />,
                      },
                      {
                        path: "dashboard",
                        element: (
                          <>
                            <DeepLinkRedirect isRoute={isAppRoute} />
                            <DashboardOverview />
                          </>
                        ),
                      },
                      // Area modules (modules/<area>/routes.tsx), same paths as the old consoles.
                      // ── data area module (modules/data): /app/:itemId/data-gateway/*, /app/:itemId/storage/* (the old console URLs) ──
                      ...dataRoutes,
                      // ── localization area module (modules/localization) ──
                      ...localizationRoutes,
                      // ── logic area module (modules/logic): /app/:itemId/workflow, schedule, functions, proxy (the old console URLs; the old open-in-os/actions bookmark redirects to os Actions) ──
                      ...logicRoutes,
                      {
                        path: "secret-management",
                        element: <SecretManagementLayout />,
                        children: [
                          {
                            index: true,
                            element: <Navigate to="my-services" replace />,
                          },
                          {
                            path: "secret",
                            element: <SecretList />,
                          },
                          {
                            path: "my-services",
                            element: <MyServicesPage />,
                          },
                          // Redirect from the retired "managed-services" path
                          {
                            path: "managed-services",
                            element: <Navigate to="/app/secret-management/my-services" replace />,
                          },
                          {
                            path: "oidc",
                            children: [
                              {
                                index: true,
                                element: <OIDC />,
                              },
                              {
                                path: OIDC_BRANDING_ROUTE_PATH,
                                element: <OidcBrandingPage />,
                              },
                              {
                                path: OIDC_CLIENT_ROUTE_PATH,
                                element: <OidcClientPage />,
                              },
                            ],
                          },
                          {
                            path: "client-credentials",
                            element: <ClientCredentials />,
                          },
                          {
                            path: "identity-providers",
                            element: <IdentityProviderPage />,
                          },
                          {
                            path: "sso",
                            element: <SSO />,
                          },
                          {
                            path: "external-idp",
                            element: <Certificates />,
                          },
                          {
                            path: "captcha",
                            element: <ConfigureCaptcha />,
                          },
                          {
                            path: "api-verification",
                            element: <ApiVerificationPage />,
                          },
                          {
                            path: "mfa",
                            element: <ConfigureMFA />,
                          },
                          // Temporarily disabled
                          // {
                          //   path: "magic-url",
                          //   element: <MagicUrls />,
                          //   children: [
                          //     {
                          //       path: ":id",
                          //       element: <MagicUrlDetailsPage />,
                          //     },
                          //   ],
                          // },
                          // Storage and the Data Gateway are configured in the data area module now; the old
                          // secret-management pages redirect there (../.. is /app/:itemId).
                          {
                            path: "storage",
                            element: <Navigate to="../../storage" replace />,
                          },
                          {
                            path: "data-gateway",
                            element: <Navigate to="../../data-gateway/configuration" replace />,
                          },
                          {
                            path: "actions",
                            element: <ActionsPage />,
                          },
                          {
                            path: "webhooks",
                            children: [
                              {
                                index: true,
                                element: <WebhooksPage />,
                              },
                              {
                                path: ":id",
                                element: <WebhookDetailsPage />,
                              },
                            ],
                          },
                          {
                            path: "email",
                            element: <EmailConfigurationPage />,
                          },
                          {
                            // /notification, /notification/new, /notification/push, /notification/push/devices, /notification/<id>
                            path: "notification/:notificationId?/:notificationSub?",
                            element: <NotificationConfigurationListPage />,
                          },
                          {
                            path: "external-idp",
                            element: <Certificates />,
                          },
                          {
                            path: "integration",
                            element: <IntegrationPage />,
                          },
                          // Temporarily disabled
                          // {
                          //   path: "ai-models",
                          //   element: <AIModels />,
                          //   children: [
                          //     {
                          //       path: ":provider",
                          //       element: <AiModelSelectedRoute />,
                          //     },
                          //   ],
                          // },
                        ],
                      },
                      {
                        path: "idp/*",
                        element: <LegacyIdpRedirect />,
                      },
                      {
                        path: "iam",
                        element: <AuthenticationConfigLayout />,
                        children: [
                          {
                            index: true,
                            element: <Navigate to="settings" replace />,
                          },
                          {
                            path: "settings",
                            element: <IdpSettingsPage />,
                          },
                          {
                            path: "oidc-template",
                            element: <OidcTemplate />,
                          },
                          {
                            path: "users",
                            element: <Users />,
                          },
                          {
                            path: "user",
                            element: <Navigate to="../users" replace />,
                          },
                          {
                            path: "user-detail",
                            element: <Navigate to="../users" replace />,
                          },
                          {
                            path: "user-detail/:id",
                            element: <IamUserDetailPage />,
                          },
                          {
                            path: "organizations",
                            element: <Organizations />,
                          },
                          {
                            path: "organization",
                            element: <Navigate to="../organizations" replace />,
                          },
                          {
                            path: "organization-detail",
                            element: <Navigate to="../organizations" replace />,
                          },
                          {
                            path: "organization-detail/:orgId",
                            element: <IamOrgDetailPage />,
                          },
                          {
                            path: "roles",
                            element: <Roles />,
                          },
                          {
                            path: "role",
                            element: <Navigate to="../roles" replace />,
                          },
                          {
                            path: "role-detail",
                            element: <Navigate to="../roles" replace />,
                          },
                          {
                            path: "role-detail/:id",
                            element: <IamRoleDetailPage />,
                          },
                          {
                            path: "permissions",
                            element: <Permissions />,
                          },
                          {
                            path: "data-access",
                            element: <DataAccessPage />,
                          },
                          {
                            path: "signup-link-configurations",
                            element: <SignupLinkConfigurations />,
                          },
                          {
                            path: "signup-link-activity",
                            element: <SignupLinkActivity />,
                          },
                          {
                            path: "permission",
                            element: <Navigate to="../permissions" replace />,
                          },
                          {
                            path: "permission-detail",
                            element: <Navigate to="../permissions" replace />,
                          },
                          {
                            path: "permission-detail/new",
                            element: <IamAddPermissionPage />,
                          },
                          {
                            path: "permission-detail/:id",
                            element: <IamPermissionDetailPage />,
                          },
                        ],
                      },
                      {
                        path: "api-settings",
                        element: <ApiSettingsPage />,
                      },
                      {
                        path: "email-management",
                        element: <EmailManagementLayout />,
                        children: [
                          {
                            index: true,
                            element: <EmailPage />,
                          },
                          {
                            path: "new-communication",
                            element: <NewCommunication />,
                          },
                          {
                            path: "communications/:id",
                            element: <EmailCommunicationDetailsPage />,
                          },
                          {
                            path: "communications/:id/edit",
                            element: <EmailTemplateEditPage />,
                          },
                          {
                            path: "usage/:id",
                            element: <EmailUsageDetailsPage />,
                          },
                        ],
                      },
                      {
                        path: "ai-credits",
                        element: <AiCreditsPage />,
                      },
                      // Platform admin: impersonated into the root tenant only (the guard asks the server).
                      {
                        path: "platform-admin",
                        children: [
                          { index: true, element: <PlatformAdminIndexRedirect /> },
                          {
                            path: "tenants",
                            element: (
                              <PlatformAdminRoute>
                                <PlatformTenantsPage />
                              </PlatformAdminRoute>
                            ),
                          },
                          {
                            path: "banners",
                            element: (
                              <PlatformAdminRoute capability="canManageBanners">
                                <PlatformBannersPage />
                              </PlatformAdminRoute>
                            ),
                          },
                          {
                            path: "banners/new",
                            element: (
                              <PlatformAdminRoute capability="canManageBanners">
                                <PlatformBannerEditorPage />
                              </PlatformAdminRoute>
                            ),
                          },
                          {
                            path: "banners/:bannerId",
                            element: (
                              <PlatformAdminRoute capability="canManageBanners">
                                <PlatformBannerEditorPage />
                              </PlatformAdminRoute>
                            ),
                          },
                        ],
                      },
                      // ── Area modules (modules/<area>/routes.tsx), mounted at /app/:itemId/<area>/* ──
                      // Kept under its own `monitor/` segment, not spread here: monitor's `dashboard` collides with
                      // os's `/app/:itemId/dashboard` above. Its links use useMonitorPath.
                      { path: "monitor", children: monitorRoutes },
                      {
                        path: "lmt",
                        element: <LmtLayout />,
                        children: [
                          {
                            index: true,
                            element: <Navigate to="usage" replace />,
                          },
                          { path: "usage", element: <UsageRoute /> },
                          { path: "tracing", element: <TracingRoute /> },
                          {
                            path: "tracing/:traceId",
                            element: <LmtTraceDetailRoute />,
                          },
                          {
                            path: "tracing/timeline/:traceId",
                            element: <LmtTraceDetailsRedirect />,
                          },
                          {
                            path: "logs",
                            element: <Outlet />,
                            children: [
                              {
                                index: true,
                                element: <LogsRoute />,
                              },
                              {
                                path: ":serviceName",
                                element: <LmtServiceLogsRoute />,
                              },
                              {
                                path: ":serviceName/trace/:traceId",
                                element: <LmtServiceLogTraceRoute />,
                              },
                            ],
                          },
                        ],
                      },
                    ],
                  },
                ],
              },
            ],
          },

          // Entering the local app at the bare origin should always begin at
          // the public login route. PublicGuard will forward an already
          // authenticated user to the application as usual.
          { path: "/", element: <Navigate to="/login" replace /> },
          // ── Catch-all: redirect to login ──

          { path: "*", element: <Navigate to="/app/console" replace /> },
        ],
      },
    ],
  },
]);
