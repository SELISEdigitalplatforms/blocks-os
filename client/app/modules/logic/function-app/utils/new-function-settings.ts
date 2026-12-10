import { createFunctionPermission } from "@/modules/logic/function-app/services/function-permission.service";
import { rememberResource } from "@/modules/logic/function-app/hooks/use-function-permission";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

/** A new function is a Private web function. */
export const NEW_FUNCTION_SETTINGS: IFunctionSettings = { triggers: ["http"], visibility: "private" };

/**
 * Settings of a new function: Private with a new IAM permission when the user may create one. When IAM refuses or
 * cannot be reached, the function is still made (Private, no permission): its Trigger page offers [Create].
 */
export const newFunctionSettings = async (functionId: string, canCreatePermission: boolean): Promise<IFunctionSettings> => {
  if (!canCreatePermission) return NEW_FUNCTION_SETTINGS;
  try {
    const resource = await createFunctionPermission(functionId);
    rememberResource(functionId, resource);
    return { ...NEW_FUNCTION_SETTINGS, access: { resource } };
  } catch {
    // Not lost: the Trigger page shows "Permission not in IAM yet" with [Create].
    return NEW_FUNCTION_SETTINGS;
  }
};
