/**
 * Older permissions the Functions workspace made in IAM for a function's `access.resource` (`fn::<id>::call`): resource
 * group `functions`, tags `function-app` and `function:<id>`. New ones (`fn::<id>::<suffix>`, group `fn`) carry no tags.
 * Both stay in IAM when the function is removed.
 */
export const FUNCTIONS_RESOURCE_GROUP = "functions";
export const FUNCTION_APP_TAG = "function-app";
const FUNCTION_TAG_PREFIX = "function:";

export const isFunctionsGroup = (groupName: string) => groupName === FUNCTIONS_RESOURCE_GROUP;

/** The id of the function that made this permission, or null for any other permission. */
export const functionIdOf = (permission: { tags?: readonly string[] | null }): string | null => {
  const tags = permission.tags ?? [];
  if (!tags.includes(FUNCTION_APP_TAG)) return null;
  const tag = tags.find((value) => value.startsWith(FUNCTION_TAG_PREFIX));
  const id = tag?.slice(FUNCTION_TAG_PREFIX.length) ?? "";
  return /^[a-z0-9][a-z0-9-]{0,62}$/.test(id) ? id : null;
};
