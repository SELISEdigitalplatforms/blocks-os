import { api } from "@/lib/http-client";
import { LANGUAGE_ENDPOINTS } from "@/modules/logic/workflow/constants/localization.endpoint.constant";
import { ILanguageConfig } from "@/modules/logic/workflow/models/language";

class LanguageManagerService {
  private readonly LogicHttpClient = api.logic;
  fetchBlocksLanguages = (): Promise<ILanguageConfig[]> => {
    return this.LogicHttpClient.get(
      `${LANGUAGE_ENDPOINTS.GETS}`
    );
  };
}

export const languageManagerService = new LanguageManagerService();
// DEADCODE 2026-07-29: default export has no importers (consumers use the languageManagerService instance); commented pending review
// export default LanguageManagerService;
