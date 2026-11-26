import type { LogServiceRow } from "@blocks-lmt/models/log-entry.model";
import type { LucideIcon } from "lucide-react";
import {
  Bot,
  Network,
  Palette,
  Rocket,
  Shield,
  Wrench,
} from "lucide-react";
import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.lmt";

export const LOG_SERVICE_ICONS = {
  iam: Shield,
  os: Network,
  release: Rocket,
  utilities: Wrench,
  studio: Palette,
  agent: Bot,
} satisfies Record<LogServiceRow["icon"], LucideIcon>;

export const getLogServices = (): LogServiceRow[] => [
  {
    id: "blocks-iam",
    name: "Blocks IAM",
    routeSlug: "iam",
    icon: "iam",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.SIGN_IN_TOKEN_ROLE_AND"),
    status: "running",
  },
  {
    id: "blocks-os-net-react",
    name: "Blocks OS",
    routeSlug: "os",
    icon: "os",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.CORE_PLATFORM_AND_WORKSPACE"),
    status: "running",
  },
  {
    id: "blocks-release",
    name: "Blocks Release",
    routeSlug: "release",
    icon: "release",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.BUILD_PROMOTE_AND_DEPLOY_EVENTS"),
    status: "running",
  },
  {
    id: "blocks-utilities",
    name: "Blocks Utilities",
    routeSlug: "utilities",
    icon: "utilities",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.SHARED_HELPER_SERVICES_AND_CROSS"),
    status: "running",
  },
  {
    id: "blocks-studio",
    name: "Blocks Studio",
    routeSlug: "studio",
    icon: "studio",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.BUILDER_AND_WORKSPACE_EDITING_LOGS"),
    status: "running",
  },
  {
    id: "blocks-agent",
    name: "Blocks Agent",
    routeSlug: "agent",
    icon: "agent",
    description: tStatic(I18N_MODULE, "LOGS_CONSTANT.AI_AGENT_ORCHESTRATION_AND_TOOL"),
    status: "running",
  },
];
