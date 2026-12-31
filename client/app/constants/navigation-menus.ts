import { navText } from "@/constants/nav-text";
import { localizationMenuGroup } from "@/modules/localization/nav";
import { logicMenuGroup } from "@/modules/logic/nav";
import { monitorMenuGroup } from "@/modules/monitor/nav";
import { Menu } from "@/models/menu-models";
import {
  BadgeCheck,
  BarChart3,
  Bell,
  BookMinus,
  BrainCircuit,
  Building2,
  Coins,
  CreditCard,
  Database,
  Fingerprint,
  GitBranch,
  Globe,
  Home,
  Key,
  KeyRound,
  Layers,
  Link2,
  Lock,
  Mail,
  Megaphone,
  Network,
  Package,
  Plug,
  ScrollText,
  Settings,
  ShieldAlert,
  ShieldCheck,
  SlidersHorizontal,
  Smartphone,
  Ticket,
  Users,
  Webhook,
  Zap,
} from "lucide-react";

export const navigationMenus: Menu[] = [
  {
    id: "overview-project",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.OVERVIEW");
    },
    path: "/app/dashboard",
    icon: Home,
    get desc() {
      return navText("NAVIGATION_MENUS.PROJECT_OVERVIEW_AND_INSIGHTS");
    },
  },
  { type: "separator", id: "separator-overview" },
  {
    id: "environments",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.ENVIRONMENTS");
    },
    path: "/app/project/environments",
    icon: Package,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_PROJECT_ENVIRONMENTS_AND_CONFIGURATIONS");
    },
  },
  {
    id: "people",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.PEOPLE");
    },
    path: "/app/project/people",
    icon: Users,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_PROJECT_MEMBERS_AND_PERMISSIONS");
    },
  },
  {
    id: "repositories",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.REPOSITORIES");
    },
    path: "/app/project/repositories",
    icon: BookMinus,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_CODE_REPOSITORIES_AND_INTEGRATIONS");
    },
  },
  {
    id: "settings",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.PROJECT_SETTINGS");
    },
    path: "/app/project/settings",
    icon: Settings,
    get desc() {
      return navText("NAVIGATION_MENUS.CONFIGURE_PROJECT_DETAILS_AND_PREFERENCES");
    },
  },
  {
    id: "subscription-usage",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.SUBSCRIPTION_USAGE");
    },
    path: "/app/project/subscription-usage",
    icon: CreditCard,
    get desc() {
      return navText("NAVIGATION_MENUS.VIEW_SUBSCRIPTION_DETAILS_AND_USAGE");
    },
  },
  { type: "separator", id: "separator-identity" },
  {
    id: "service-identity__secret-management",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.SECRETS_CONFIGS");
    },
    path: "/app/secret-management",
    icon: Lock,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_SECRETS_CONFIGS_AND_CREDENTIALS");
    },
    children: [
      {
        id: "secret-management",
        type: "menu",
        get name() {
          return navText("NAVIGATION_MENUS.SECRET");
        },
        path: "/app/secret-management/secret",
        feature: "secrets",
        icon: KeyRound,
        get desc() {
          return navText("NAVIGATION_MENUS.SECURELY_MANAGE_API_AND_SERVICE");
        },
      },
      {
        id: "my-services",
        type: "menu",
        get name() {
          return navText("NAVIGATION_MENUS.MY_SERVICES");
        },
        path: "/app/secret-management/my-services",
        feature: "services",
        icon: Layers,
        get desc() {
          return navText("NAVIGATION_MENUS.SERVICE_LEVEL_SECRETS_AND_CONFIGURATIONS");
        },
      },
      {
        id: "oidc",
        get name() {
          return navText("NAVIGATION_MENUS.OIDC");
        },
        type: "menu",
        path: "/app/secret-management/oidc",
        feature: "oidc",
        icon: ShieldCheck,
        get desc() {
          return navText("NAVIGATION_MENUS.OPENID_CONNECT_CONFIGURATIONS_AND_CLIENTS");
        },
      },
      {
        id: "client-credentials",
        get name() {
          return navText("NAVIGATION_MENUS.CLIENT_CREDENTIALS");
        },
        path: "/app/secret-management/client-credentials",
        feature: "client-credentials",
        icon: Fingerprint,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_CLIENT_CREDENTIALS_AND_ACCESS");
        },
        type: "menu",
      },
      {
        id: "identity-providers",
        get name() {
          return navText("NAVIGATION_MENUS.IDENTITY_PROVIDER");
        },
        path: "/app/secret-management/identity-providers",
        feature: "identity-providers",
        icon: Building2,
        get desc() {
          return navText("NAVIGATION_MENUS.CONFIGURE_IDENTITY_PROVIDERS_AND_FEDERATION");
        },
        type: "menu",
      },

      {
        id: "external-idp",
        get name() {
          return navText("NAVIGATION_MENUS.EXTERNAL_IDP");
        },
        path: "/app/secret-management/external-idp",
        feature: "external-idp",
        icon: Globe,
        get desc() {
          return navText("NAVIGATION_MENUS.EXTERNAL_IDENTITY_PROVIDERS_CERTIFICATES");
        },
        type: "menu",
      },
      {
        id: "captcha",
        get name() {
          return navText("NAVIGATION_MENUS.CAPTCHA");
        },
        path: "/app/secret-management/captcha",
        feature: "captcha",
        icon: ShieldAlert,
        get desc() {
          return navText("NAVIGATION_MENUS.BOT_PROTECTION_CONFIGURATION");
        },
        type: "menu",
      },
      {
        id: "api-verification",
        get name() {
          return navText("NAVIGATION_MENUS.API_VERIFICATION");
        },
        path: "/app/secret-management/api-verification",
        feature: "api-verification",
        icon: BadgeCheck,
        get desc() {
          return navText("NAVIGATION_MENUS.CHOOSE_WHICH_APIS_NEED_A_CHECK");
        },
        type: "menu",
      },
      {
        id: "mfa",
        get name() {
          return navText("NAVIGATION_MENUS.MFA");
        },
        path: "/app/secret-management/mfa",
        feature: "mfa",
        icon: Smartphone,
        get desc() {
          return navText("NAVIGATION_MENUS.MULTI_FACTOR_AUTHENTICATION_SETTINGS");
        },
        type: "menu",
      },

      {
        id: "magic-url",
        get name() {
          return navText("NAVIGATION_MENUS.MAGIC_URL");
        },
        path: "/app/secret-management/magic-url",
        icon: Link2,
        get desc() {
          return navText("NAVIGATION_MENUS.PASSWORD_LESS_MAGIC_LINK_SETTINGS");
        },
        type: "menu",
        disabled: true, // Temporarily disabled
      },
      {
        id: "email",
        get name() {
          return navText("common:EMAIL");
        },
        path: "/app/secret-management/email",
        feature: "email",
        icon: Mail,
        get desc() {
          return navText("NAVIGATION_MENUS.EMAIL_PROVIDER_CONFIGURATION");
        },
        type: "menu",
      },
      {
        id: "notification",
        get name() {
          return navText("NAVIGATION_MENUS.NOTIFICATION");
        },
        path: "/app/secret-management/notification",
        feature: "notification",
        icon: Bell,
        get desc() {
          return navText("NAVIGATION_MENUS.PUSH_NOTIFICATION_SETTINGS");
        },
        type: "menu",
      },
      {
        id: "actions",
        get name() {
          return navText("NAVIGATION_MENUS.ACTIONS");
        },
        path: "/app/secret-management/actions",
        feature: "actions",
        icon: Zap,
        get desc() {
          return navText("NAVIGATION_MENUS.CHOOSE_WHAT_RUNS_WHEN_SOMETHING_HAPPENS");
        },
        type: "menu",
      },
      {
        id: "webhooks",
        get name() {
          return navText("NAVIGATION_MENUS.WEBHOOKS");
        },
        path: "/app/secret-management/webhooks",
        feature: "webhooks",
        icon: Webhook,
        get desc() {
          return navText("NAVIGATION_MENUS.SEND_ACTIONS_TO_YOUR_OWN_SYSTEMS");
        },
        type: "menu",
      },
      {
        id: "ai-models",
        get name() {
          return navText("NAVIGATION_MENUS.AI_MODELS");
        },
        path: "/app/secret-management/ai-models",
        icon: BrainCircuit,
        get desc() {
          return navText("NAVIGATION_MENUS.AI_MODEL_INTEGRATIONS");
        },
        type: "menu",
        disabled: true, // Temporarily disabled
      },
      {
        id: "integration",
        get name() {
          return navText("NAVIGATION_MENUS.INTEGRATIONS");
        },
        path: "/app/secret-management/integration",
        feature: "integrations",
        icon: Plug,
        get desc() {
          return navText("NAVIGATION_MENUS.SET_UP_THIS_PROJECTS_BLOCKS");
        },
        type: "menu",
      },
    ],
  },
  {
    id: "service-identity__api-settings",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.API_SETTINGS");
    },
    path: "/app/api-settings",
    icon: Settings,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_API_KEYS_AND_SETTINGS");
    },
    disabled: true, // Temporarily disabled
  },
  {
    id: "service-identity__authentication",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.IDENTITY_ACCESS");
    },
    path: "/app/iam",
    icon: Key,
    children: [
      {
        id: "settings",
        get name() {
          return navText("common:SETTINGS");
        },
        path: "/app/iam/settings",
        feature: "iam-settings",
        icon: SlidersHorizontal,
        get desc() {
          return navText("NAVIGATION_MENUS.TENANT_IAM_AUTH_ORGANIZATION");
        },
        type: "menu",
      },

      {
        id: "users",
        get name() {
          return navText("NAVIGATION_MENUS.USERS");
        },
        // Path is intentionally "user" (not "users"): sidebar expansion uses
        // pathname.startsWith(menu.path), and detail pages live at
        // "/iam/user-detail/:id" which does not start with "/iam/users".
        path: "/app/iam/user",
        feature: "users",
        icon: Users,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_USERS");
        },
        type: "menu",
      },
      {
        id: "organizations",
        get name() {
          return navText("NAVIGATION_MENUS.ORGANIZATIONS");
        },
        // Path is intentionally "organization" (not "organizations"): sidebar expansion uses
        // pathname.startsWith(menu.path), and detail pages live at
        // "/iam/organization-detail/:orgId" which does not start with "/iam/organizations".
        path: "/app/iam/organization",
        feature: "organizations",
        icon: Building2,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_ORGANIZATIONS");
        },
        type: "menu",
      },
      {
        id: "roles",
        get name() {
          return navText("NAVIGATION_MENUS.ROLES");
        },
        // Path is intentionally "role" (not "roles"): sidebar expansion uses
        // pathname.startsWith(menu.path), and detail pages live at
        // "/iam/role-detail/:id" which does not start with "/iam/roles".
        path: "/app/iam/role",
        feature: "roles",
        icon: ShieldCheck,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_ROLES");
        },
        type: "menu",
      },
      {
        id: "permissions",
        get name() {
          return navText("NAVIGATION_MENUS.PERMISSIONS");
        },
        // Path is intentionally "permission" (not "permissions"): sidebar expansion uses
        // pathname.startsWith(menu.path), and detail pages live at
        // "/iam/permission-detail/:id" which does not start with "/iam/permissions".
        path: "/app/iam/permission",
        feature: "permissions",
        icon: Lock,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_PERMISSIONS");
        },
        type: "menu",
      },
      {
        id: "data-access",
        get name() {
          return navText("NAVIGATION_MENUS.DATA_ACCESS");
        },
        path: "/app/iam/data-access",
        feature: "data-access",
        icon: Database,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_UPDATE_ACCESS_FOR_PLATFORM");
        },
        type: "menu",
      },
      {
        id: "signup-link-configurations",
        get name() {
          return navText("NAVIGATION_MENUS.ONE_CLICK_SIGNUP");
        },
        // Plural is safe here, unlike the siblings above: this screen edits in dialogs
        // rather than detail routes, so there is no sibling path for startsWith to swallow.
        // It shares the "/app/iam/signup-link" prefix with the hidden activity route below,
        // but neither path is a prefix of the other, so expansion highlights exactly one.
        path: "/app/iam/signup-link-configurations",
        feature: "signup-links",
        icon: Ticket,
        get desc() {
          return navText("NAVIGATION_MENUS.MANAGE_CONFIGURATIONS_THAT_ONE_CLICK");
        },
        type: "menu",
      },
      // Hidden from the sidebar for now. The route, the page and its summary endpoint are
      // all still live, so /app/iam/signup-link-activity works if you go to it directly --
      // restoring the entry is uncommenting this and the Activity icon import.
      // {
      //   id: "signup-link-activity",
      //   name: "Signup Link Activity",
      //   path: "/app/iam/signup-link-activity",
      //   icon: Activity,
      //   desc: "Review per-configuration signup link activity counts",
      //   type: "menu",
      // },
    ],
  },
  { type: "separator", id: "separator-data" },
  {
    id: "service-data",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.DATA");
    },
    path: "/app/data-gateway",
    icon: Database,
    get desc() {
      return navText("NAVIGATION_MENUS.DATA_GATEWAY_AND_STORAGE_CONSOLE");
    },
    children: [
      {
        id: "data-console__data-gateway",
        type: "menu",
        feature: "data-gateway",
        get name() {
          return navText("NAVIGATION_MENUS.DATA_GATEWAY");
        },
        path: "/app/data-gateway",
        icon: Network,
        get desc() {
          return navText("NAVIGATION_MENUS.PER_PROJECT_DATA_SOURCE_CONFIGURATION");
        },
      },
      {
        id: "data-console__storage",
        type: "menu",
        get name() {
          return navText("NAVIGATION_MENUS.STORAGE");
        },
        path: "/app/storage",
        feature: "storage",
        icon: Layers,
        get desc() {
          return navText("NAVIGATION_MENUS.FILE_AND_OBJECT_STORAGE");
        },
      },
    ],
  },
  { type: "separator", id: "separator-logic" },
  logicMenuGroup,
  { type: "separator", id: "separator-localization" },
  localizationMenuGroup,
  { type: "separator", id: "separator-email-management" },
  {
    id: "service-identity__email-management",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.EMAIL_MANAGEMENT");
    },
    path: "/app/email-management",
    feature: "email-management",
    icon: Mail,
    get desc() {
      return navText("NAVIGATION_MENUS.MANAGE_EMAIL_TEMPLATES_AND_MAILBOX");
    },
  },
  { type: "separator", id: "separator-monitor" },
  monitorMenuGroup,
  { type: "separator", id: "separator-lmt" },
  {
    id: "service-identity__lmt",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.LOGS_TRACES");
    },
    path: "/app/lmt",
    icon: Zap,
    children: [
      {
        id: "usage",
        get name() {
          return navText("NAVIGATION_MENUS.USAGE");
        },
        path: "/app/lmt/usage",
        feature: "traces",
        icon: BarChart3,
        get desc() {
          return navText("NAVIGATION_MENUS.MONITOR_API_CALL_METRICS");
        },
        type: "menu",
      },
      {
        id: "tracing",
        get name() {
          return navText("NAVIGATION_MENUS.TRACING");
        },
        path: "/app/lmt/tracing",
        feature: "traces",
        icon: GitBranch,
        get desc() {
          return navText("NAVIGATION_MENUS.TRACE_REQUESTS_ACROSS_SERVICES");
        },
        type: "menu",
      },
      {
        id: "logs",
        get name() {
          return navText("NAVIGATION_MENUS.LOGS");
        },
        path: "/app/lmt/logs",
        feature: "logs",
        icon: ScrollText,
        get desc() {
          return navText("NAVIGATION_MENUS.SEARCH_AND_VIEW_APPLICATION_LOGS");
        },
        type: "menu",
      },
    ],
  },
  { type: "separator", id: "separator-ai-credits" },
  {
    id: "ai-credits",
    type: "menu",
    get name() {
      return navText("NAVIGATION_MENUS.AI_CREDITS");
    },
    path: "/app/ai-credits",
    icon: Coins,
    get desc() {
      return navText("NAVIGATION_MENUS.AGENT_CREDIT_BALANCE_FOR_THIS");
    },
  },
];

const platformAdminTenantsMenu: Menu = {
  id: "platform-admin-tenants",
  type: "menu",
  get name() {
    return navText("NAVIGATION_MENUS.ALL_TENANTS");
  },
  path: "/app/platform-admin/tenants",
  feature: "tenants",
  icon: Building2,
  get desc() {
    return navText("NAVIGATION_MENUS.EVERY_TENANT_ON_THE_PLATFORM");
  },
};

const platformAdminBannersMenu: Menu = {
  id: "platform-admin-banners",
  type: "menu",
  get name() {
    return navText("NAVIGATION_MENUS.BANNERS");
  },
  path: "/app/platform-admin/banners",
  feature: "banners",
  icon: Megaphone,
  get desc() {
    return navText("NAVIGATION_MENUS.NOTICES_AT_THE_TOP_OF_EVERY_BLOCKS_APP");
  },
};

/** A fresh parent menu each time, so its name and description stay getters (read when the sidebar renders). */
const platformAdminMenu = (children: Menu[]): Menu => ({
  id: "platform-admin",
  type: "menu",
  get name() {
    return navText("NAVIGATION_MENUS.PLATFORM_ADMIN");
  },
  path: "/app/platform-admin",
  icon: ShieldCheck,
  get desc() {
    return navText("NAVIGATION_MENUS.MANAGE_THE_WHOLE_PLATFORM");
  },
  children,
});

/**
 * The platform admin's menus, with every page. Kept out of {@link navigationMenus} on purpose:
 * only the environment sidebar (`ScopedDashboardRoute`) adds them, through
 * {@link platformAdminMenusFor}, and only after the server has said the caller is a platform
 * admin, so no other consumer of the menu list can ever show them.
 */
export const platformAdminMenus: Menu[] = [
  { type: "separator", id: "separator-platform-admin" },
  platformAdminMenu([platformAdminTenantsMenu, platformAdminBannersMenu]),
];

/**
 * The platform admin's menus for what the server granted: All tenants with read-tenants, Banners
 * with manage-banners, and nothing without either.
 */
export const platformAdminMenusFor = (access: {
  canReadTenants: boolean;
  canManageBanners: boolean;
}): Menu[] => {
  const children = [
    ...(access.canReadTenants ? [platformAdminTenantsMenu] : []),
    ...(access.canManageBanners ? [platformAdminBannersMenu] : []),
  ];
  if (children.length === 0) return [];
  return [{ type: "separator", id: "separator-platform-admin" }, platformAdminMenu(children)];
};
