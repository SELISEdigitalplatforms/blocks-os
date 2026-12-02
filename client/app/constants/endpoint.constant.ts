import { getRuntimeEnv } from "@/lib/runtime-env";

const trimTrailingSlash = (value: string) => value.replace(/\/$/, "");

const osBase = () => trimTrailingSlash(getRuntimeEnv("BLOCKS_OS_BASE_URL"));

export const API_BASES = {
  COMMUNICATION: "/api",
  CLOUD_CONFIGURATION: "/api",
  UDS: "/api",
  UILM: "/api",
  UTILITIES: "/api",
  CLOUD_BUILD: "/api",
  IAM: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_IAM_BASE_URL"))}/api`,
  IDENTIFIER: "/api",
  LMT: "/api",
  MFA: "/api",
  ALERT: "/api",
  AI: "/api",
  OS: `${osBase()}/api`,
  // The logic area is served by the os host under /api/logic.
  LOGIC: `${osBase()}/api/logic`,
  RELEASE: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_RELEASE_BASE_URL"))}/api`,
  STUDIO: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_STUDIO_BASE_URL"))}/api`,
} as const;
