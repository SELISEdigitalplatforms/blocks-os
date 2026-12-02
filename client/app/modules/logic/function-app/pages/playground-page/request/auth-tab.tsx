import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { cn } from "@/lib/utils";
import { useSameFunctionHost } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { AUTH_MODES, type AuthMode, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IAuthTabProps {
  draft: IRequestDraft;
  onChange: (patch: Partial<IRequestDraft>) => void;
}

const MODE_TEXT: Record<AuthMode, { title: string; hint: string }> = {
  cookie: { title: "PG.AUTH_COOKIE", hint: "PG.AUTH_COOKIE_HINT" },
  none: { title: "PG.AUTH_NONE", hint: "PG.AUTH_NONE_HINT" },
  bearer: { title: "PG.AUTH_BEARER", hint: "PG.AUTH_BEARER_HINT" },
};

/**
 * Who the call is made as. "Signed in as me" sends the browser's sign-in cookie (`credentials: "include"`, no
 * Authorization); it works only when this page runs on the host that serves `/api/fn`. A pasted token lives in this
 * tab only; it is never saved or kept in history.
 */
export const AuthTab = ({ draft, onChange }: Readonly<IAuthTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const sameHost = useSameFunctionHost();
  return (
    <div className="flex flex-col gap-3">
      <RadioGroup className="grid gap-3 sm:grid-cols-3" value={draft.authMode} onValueChange={(value) => onChange({ authMode: value as AuthMode })} aria-label={t("PG.AUTH")}>
        {AUTH_MODES.map((mode) => (
          <label
            key={mode}
            htmlFor={`auth-${draft.id}-${mode}`}
            className={cn("flex cursor-pointer items-start gap-3 rounded-md border p-3", draft.authMode === mode && "border-primary bg-primary/5")}
          >
            <RadioGroupItem id={`auth-${draft.id}-${mode}`} value={mode} className="mt-0.5" />
            <span className="flex flex-col">
              <span className="text-sm font-medium">{t(MODE_TEXT[mode].title)}</span>
              <span className="text-xs text-medium-emphasis">{t(MODE_TEXT[mode].hint)}</span>
            </span>
          </label>
        ))}
      </RadioGroup>
      {draft.authMode === "cookie" && !sameHost && (
        <p role="note" className="rounded-md border border-warning-300 p-2 text-xs text-warning-800">
          {t("PG.AUTH_COOKIE_OTHER_HOST")}
        </p>
      )}
      {draft.authMode === "bearer" && (
        <Input
          aria-label={t("PG.TOKEN")}
          type="password"
          autoComplete="off"
          className="font-mono text-xs"
          placeholder={t("PG.TOKEN_PLACEHOLDER", { example: "{{token}}" })}
          value={draft.token}
          onChange={(event) => onChange({ token: event.target.value })}
        />
      )}
      <p className="text-xs text-medium-emphasis">{t("PG.TOKEN_NEVER_SAVED")}</p>
    </div>
  );
};
