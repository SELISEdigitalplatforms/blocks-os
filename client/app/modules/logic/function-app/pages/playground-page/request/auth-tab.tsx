import { useT } from "@seliseblocks/genesis-os";
import { ClipboardPaste, Eye, EyeOff, X } from "lucide-react";
import { useState } from "react";
import { Input } from "@/components/ui-kits/input/input";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { AuthTokenSummary } from "@/modules/logic/function-app/pages/playground-page/request/auth-token-summary";
import { AUTH_MODES, type AuthMode, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { normalizeToken } from "@/modules/logic/function-app/utils/playground/token";

interface IAuthTabProps {
  draft: IRequestDraft;
  onChange: (patch: Partial<IRequestDraft>) => void;
  tenantKey: string;
  values: ReadonlyMap<string, string>;
}

const MODE_TEXT: Record<AuthMode, { title: string; hint: string }> = {
  none: { title: "PG.AUTH_NONE", hint: "PG.AUTH_NONE_HINT" },
  bearer: { title: "PG.AUTH_BEARER", hint: "PG.AUTH_BEARER_HINT" },
};

const ICON_BUTTON = "flex h-9 shrink-0 items-center gap-1 rounded-sm border px-2 text-xs font-medium text-medium-emphasis hover:text-high-emphasis";

/** Who the call is made as: nobody, or a pasted user token. A token lives in this tab only; it is never saved or kept in history. */
export const AuthTab = ({ draft, onChange, tenantKey, values }: Readonly<IAuthTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [shown, setShown] = useState(false);
  const setToken = (raw: string) => onChange({ token: normalizeToken(raw) });
  const paste = async () => {
    try {
      setToken(await globalThis.navigator.clipboard.readText());
    } catch {
      // Clipboard blocked: the person pastes into the field by hand.
    }
  };
  return (
    <div className="flex flex-col gap-3">
      <RadioGroup className="grid gap-3 sm:grid-cols-2" value={draft.authMode} onValueChange={(value) => onChange({ authMode: value as AuthMode })} aria-label={t("PG.AUTH")}>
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
      {draft.authMode === "bearer" && (
        <>
          <div className="flex items-center gap-2">
            <Input
              aria-label={t("PG.TOKEN")}
              type={shown ? "text" : "password"}
              autoComplete="off"
              spellCheck={false}
              className="font-mono text-xs"
              placeholder={t("PG.TOKEN_PLACEHOLDER")}
              value={draft.token}
              onChange={(event) => setToken(event.target.value)}
            />
            <button type="button" className={ICON_BUTTON} aria-label={shown ? t("PG.TOKEN_HIDE") : t("PG.TOKEN_SHOW")} aria-pressed={shown} onClick={() => setShown((value) => !value)}>
              {shown ? <EyeOff className="h-4 w-4" aria-hidden="true" /> : <Eye className="h-4 w-4" aria-hidden="true" />}
            </button>
            <button type="button" className={ICON_BUTTON} onClick={paste}>
              <ClipboardPaste className="h-4 w-4" aria-hidden="true" />
              <span>{t("PG.PASTE")}</span>
            </button>
            <button type="button" className={ICON_BUTTON} disabled={draft.token === ""} onClick={() => setToken("")}>
              <X className="h-4 w-4" aria-hidden="true" />
              <span>{t("PG.CLEAR")}</span>
            </button>
          </div>
          <AuthTokenSummary token={draft.token} tenantKey={tenantKey} values={values} />
        </>
      )}
    </div>
  );
};
