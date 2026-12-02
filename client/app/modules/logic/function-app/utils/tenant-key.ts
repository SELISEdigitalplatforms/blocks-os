/**
 * The project key (`x-blocks-key`) of every function call is the selected project's tenant id. It is set by the
 * console only: a header or query parameter with that name typed by the person is dropped, never sent.
 */
export const TENANT_KEY_NAME = "x-blocks-key";

/** True for the project key name, in any letter case. */
export const isTenantKeyName = (name: string) => name.trim().toLowerCase() === TENANT_KEY_NAME;

/** The headers without any `x-blocks-key`, then `x-blocks-key` = the tenant id, set last. */
export const withTenantKey = (headers: Readonly<Record<string, string>>, tenantKey: string): Record<string, string> => ({
  ...Object.fromEntries(Object.entries(headers).filter(([name]) => !isTenantKeyName(name))),
  [TENANT_KEY_NAME]: tenantKey,
});

/** An address with every `x-blocks-key` query parameter removed, then `x-blocks-key` = the tenant id added last. */
export const addressWithTenantKey = (address: string, tenantKey: string): string => {
  const [base, ...rest] = address.split("?");
  const query = new URLSearchParams(rest.join("?"));
  [...query.keys()].filter(isTenantKeyName).forEach((name) => query.delete(name));
  query.append(TENANT_KEY_NAME, tenantKey);
  return `${base}?${query.toString()}`;
};
