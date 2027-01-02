import { http } from "@/lib/http/http-client";
import { isHttpErrorStatus } from "@/lib/http/http-error.util";
import type { ICaptchaV3Config, ISaveCaptchaV3Payload } from "../models/captcha-v3";
import { CAPTCHA_V3_ENDPOINTS } from "../constants/endpoint.constant";

export class CaptchaV3Service {
  /** The v3 settings, or null when none are saved (the server answers that with a 404). */
  getCaptchaV3Config = (): Promise<ICaptchaV3Config | null> =>
    http.get<ICaptchaV3Config>(CAPTCHA_V3_ENDPOINTS.GET).catch((error) => {
      if (isHttpErrorStatus(error, 404)) return null;
      throw error;
    });

  /** Saves the v3 settings. `captchaSecret` may be omitted to keep the stored secret. */
  saveCaptchaV3Config = (payload: ISaveCaptchaV3Payload): Promise<ICaptchaV3Config> =>
    http.post<ICaptchaV3Config>(CAPTCHA_V3_ENDPOINTS.SAVE, payload);

  /** Archives the v3 secret and removes the settings. */
  deleteCaptchaV3Config = (): Promise<void> => http.delete<void>(CAPTCHA_V3_ENDPOINTS.DELETE);
}

export const captchaV3Service = new CaptchaV3Service();
