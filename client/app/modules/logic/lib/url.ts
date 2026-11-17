/**
 * Whether `new URL(value)` accepts the string. For form schemas that must keep the user's text as typed: used in a
 * `.refine` because zod 4's `.url()` also rewrites the value (trims it, strips tabs and newlines).
 */
export const isParseableUrl = (value: string): boolean => {
  try {
    new URL(value);
    return true;
  } catch {
    return false;
  }
};
