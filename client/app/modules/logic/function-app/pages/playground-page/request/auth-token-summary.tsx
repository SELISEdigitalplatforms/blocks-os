import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { decodeJwt, isOtherProject, normalizeToken, secondsLeft, shortSpan, tokenVariable, utcStamp } from "@/modules/logic/function-app/utils/playground/token";
import { substitute } from "@/modules/logic/function-app/utils/playground/variables";

interface IAuthTokenSummaryProps {
  token: string;
  tenantKey: string;
  values: ReadonlyMap<string, string>;
}

const Warning = ({ children }: Readonly<{ children: string }>) => (
  <p role="alert" className="text-xs text-warning-800">
    {children}
  </p>
);

/** What the token says, read from its payload only (nothing is checked, and the token itself is never shown). */
export const AuthTokenSummary = ({ token, tenantKey, values }: Readonly<IAuthTokenSummaryProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (token === "") return null;
  const variable = tokenVariable(token);
  if (variable !== null && !values.has(variable)) return <Warning>{t("PG.TOKEN_VARIABLE_UNKNOWN", { name: variable })}</Warning>;
  const resolved = normalizeToken(substitute(token, values));
  const summary = decodeJwt(resolved);
  const uses = variable !== null && <p className="text-xs text-medium-emphasis">{t("PG.TOKEN_USES_VARIABLE", { name: variable })}</p>;
  if (!summary) {
    return (
      <>
        {uses}
        <Warning>{t("PG.TOKEN_NOT_JWT")}</Warning>
      </>
    );
  }
  const left = secondsLeft(summary);
  return (
    <>
      {uses}
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-0.5 rounded-md border p-2 text-xs" aria-label={t("PG.TOKEN_SUMMARY")}>
        {summary.user && (
          <>
            <dt className="text-medium-emphasis">{t("PG.TOKEN_USER")}</dt>
            <dd className="break-all">{summary.user}</dd>
          </>
        )}
        {summary.tenantId && (
          <>
            <dt className="text-medium-emphasis">{t("PG.TOKEN_PROJECT")}</dt>
            <dd className="break-all font-mono">{summary.tenantId}</dd>
          </>
        )}
        {left !== null && (
          <>
            <dt className="text-medium-emphasis">{t("PG.TOKEN_EXPIRES")}</dt>
            <dd>{left < 0 ? t("PG.TOKEN_EXPIRED") : t("PG.TOKEN_EXPIRES_IN", { time: shortSpan(left) })}</dd>
          </>
        )}
        {summary.issuedAt !== null && (
          <>
            <dt className="text-medium-emphasis">{t("PG.TOKEN_ISSUED")}</dt>
            <dd>{utcStamp(summary.issuedAt)}</dd>
          </>
        )}
      </dl>
      {left !== null && left < 0 && <Warning>{t("PG.TOKEN_EXPIRED_WARNING", { time: shortSpan(left) })}</Warning>}
      {isOtherProject(summary, tenantKey) && <Warning>{t("PG.TOKEN_OTHER_PROJECT")}</Warning>}
      <p className="text-xs text-medium-emphasis">{t("PG.TOKEN_NOT_CHECKED")}</p>
    </>
  );
};
