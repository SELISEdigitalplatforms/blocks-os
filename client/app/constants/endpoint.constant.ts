import { getRuntimeEnv } from "@/lib/runtime-env";
import { getMergedAreaBaseUrl } from "@seliseblocks/genesis-os/lib";

const trimTrailingSlash = (value: string) => value.replace(/\/$/, "");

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
  OS: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_OS_BASE_URL"))}/api`,
  // Logic is served by the os host: BLOCKS_LOGIC_BASE_URL while it is set, else BLOCKS_OS_BASE_URL.
  LOGIC: `${trimTrailingSlash(getMergedAreaBaseUrl("BLOCKS_LOGIC_BASE_URL"))}/api`,
  RELEASE: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_RELEASE_BASE_URL"))}/api`,
  STUDIO: `${trimTrailingSlash(getRuntimeEnv("BLOCKS_STUDIO_BASE_URL"))}/api`,
} as const;
