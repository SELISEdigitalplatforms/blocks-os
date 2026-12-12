import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IFunctionAppSettings, IUpdateSettingsPayload } from "@/modules/logic/function-app/types/function-app.types";
import { isStaleVersion } from "@/modules/logic/function-app/utils/errors";

/** Tries of one read-change-write before a 409 is shown (each try reads the settings again). */
const SETTINGS_TRIES = 3;

/**
 * Read-change-write of the settings lists (paused functions, secret names), which a write replaces whole. `change` gets
 * the settings as stored now and returns the change, or null when there is nothing to do (no write). The write carries
 * the version it was based on, so a change made meanwhile (another tab, the CLI) is never lost: the server answers 409
 * and the change is made again on a fresh read, at most 3 tries.
 */
export const changeSettings = async (
  change: (current: IFunctionAppSettings) => IUpdateSettingsPayload | null,
): Promise<IFunctionAppSettings> => {
  for (let attempt = 1; ; attempt += 1) {
    const current = await functionAppService.getSettings();
    const payload = change(current);
    if (!payload) return current;
    try {
      return await functionAppService.updateSettings({ ...payload, expectedVersion: current.version });
    } catch (error) {
      if (attempt >= SETTINGS_TRIES || !isStaleVersion(error)) throw error;
    }
  }
};
