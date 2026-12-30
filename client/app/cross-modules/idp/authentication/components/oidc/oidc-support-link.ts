const MAILTO = "mailto:";
// One plain address, the same rule blocks-iam applies: no display name, second recipient or ?subject=.
const EMAIL_PATTERN = /^[A-Za-z0-9._+'-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+$/;

export const isMailtoLink = (value: string) =>
  value.startsWith(MAILTO) && EMAIL_PATTERN.test(value.slice(MAILTO.length));

/** What the admin typed, as blocks-iam stores it: an email address becomes a `mailto:` link, an empty field null. */
export const toSupportLinkUrl = (text: string): string | null => {
  const value = text.trim();
  if (!value) return null;
  return EMAIL_PATTERN.test(value) ? `${MAILTO}${value}` : value;
};

/** The stored link as the admin reads it: an email address without its `mailto:`. */
export const toSupportLinkText = (url: string | null): string => {
  if (!url) return "";
  return isMailtoLink(url) ? url.slice(MAILTO.length) : url;
};
