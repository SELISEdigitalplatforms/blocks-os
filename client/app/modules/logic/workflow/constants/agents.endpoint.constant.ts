import { API_BASES } from "@/modules/logic/constants/endpoint.constant";

export const AI_ENDPOINTS = {
  AGENT_QUERIES: `${API_BASES.AGENTS}/agents/queries`,
} as const;
