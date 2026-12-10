import { createFunctionPermission, isNoRightsError } from "@/modules/logic/function-app/services/function-permission.service";
import { rememberResource } from "@/modules/logic/function-app/hooks/use-function-permission";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

/** A new function is a Private web function. */
export const NEW_FUNCTION_SETTINGS: IFunctionSettings = { triggers: ["http"], visibility: "private" };

export interface INewFunction {
  settings: IFunctionSettings;
  /** IAM refused the permission for missing rights (or the user is known to lack them): say so, no Retry. */
  noRights: boolean;
}

/**
 * Settings of a new function: Private with a new IAM permission when the user may create one. When IAM refuses or
 * cannot be reached, the function is still made (Private, no permission): its Trigger page offers [Create] (or the
 * no-rights text). `noRights` tells the caller to show that text now.
 */
export const newFunctionSettings = async (functionId: string, canCreatePermission: boolean): Promise<INewFunction> => {
  if (!canCreatePermission) return { settings: NEW_FUNCTION_SETTINGS, noRights: true };
  try {
    const resource = await createFunctionPermission(functionId);
    rememberResource(functionId, resource);
    return { settings: { ...NEW_FUNCTION_SETTINGS, access: { resource } }, noRights: false };
  } catch (error) {
    return { settings: NEW_FUNCTION_SETTINGS, noRights: isNoRightsError(error) };
  }
};
