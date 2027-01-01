/** One API with its rule, as the list API returns it (spec §6.4). */
export interface IApiVerificationItem {
  apiName: string;
  service: string;
  supportsCaptcha: boolean;
  supportsMfa: boolean;
  isPublic: boolean;
  /** False for a rule whose API left the catalog. */
  inCatalog: boolean;
  requireCaptcha: boolean;
  requireMfa: boolean;
  allowUserless: boolean;
  allowBackground: boolean;
}

export interface IApiVerificationList {
  captchaAvailable: boolean;
  mfaAvailable: boolean;
  apis: IApiVerificationItem[];
}

/** The four choices of one API. */
export type ApiVerificationChoice = Pick<
  IApiVerificationItem,
  "requireCaptcha" | "requireMfa" | "allowUserless" | "allowBackground"
>;

export type ApiVerificationField = keyof ApiVerificationChoice;

export interface ISaveApiVerificationRulePayload extends ApiVerificationChoice {
  apiName: string;
}

export interface IDeleteApiVerificationRulePayload {
  apiName: string;
}
