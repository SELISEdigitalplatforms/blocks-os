import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { formatUiNumber } from "@/lib/ui-locale";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ISettingsSectionProps } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";
import { useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import { useProjectLimits } from "@/modules/logic/function-app/hooks/use-project-limits";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import { formatBytes, openLimitsPage } from "@/modules/logic/function-app/utils/limits";

/** The runtime's default body size (the caps come from the service rules). */
export const DEFAULT_BODY_LIMIT_BYTES = 1024 * 1024;

/** A whole number from the box, or undefined for an empty box (the default applies); null when it is not valid. */
export const parseLimit = (text: string, max: number): number | undefined | null => {
  const clean = text.trim();
  if (clean === "") return undefined;
  if (!/^\d+$/.test(clean)) return null;
  const value = Number(clean);
  return value >= 1 && value <= max ? value : null;
};

interface ILimitFieldProps {
  id: string;
  label: string;
  hint: string;
  unit: string;
  value: number | undefined;
  max: number;
  onSave: (value: number | undefined) => void;
}

const LimitField = ({ id, label, hint, unit, value, max, onSave }: Readonly<ILimitFieldProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState(value === undefined ? "" : String(value));
  const parsed = parseLimit(text, max);
  const invalid = parsed === null;

  const change = (next: string) => {
    setText(next);
    const result = parseLimit(next, max);
    if (result !== null) onSave(result);
  };

  return (
    <div className="se-field">
      <label className="se-label" htmlFor={id}>
        {label}
      </label>
      <span className="se-hint">{hint}</span>
      <div className="se-row">
        <input id={id} className="se-input se-mono max-w-48" inputMode="numeric" value={text} placeholder={t("SETTINGS_TAB.LIMIT_DEFAULT")} aria-invalid={invalid} onChange={(event) => change(event.target.value)} />
        <span className="se-hint">{unit}</span>
      </div>
      {invalid && (
        <span className="se-err" role="alert">
          {t("SETTINGS_TAB.LIMIT_INVALID", { max: formatUiNumber(max) })}
        </span>
      )}
    </div>
  );
};

/** The project's own limits next to the function's (largest body, call time limit), with a link to Limits & plan. */
const ProjectMaxHint = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const calls = useProjectLimits().data?.calls;
  if (!calls) return null;
  return (
    <p className="se-hint" data-testid="project-max-hint">
      {t("LIMITS.FUNCTION_HINT", { max: formatBytes(calls.maxBodyBytes), seconds: formatUiNumber(calls.httpTimeoutSeconds) })}{" "}
      <button type="button" className="se-link" onClick={openLimitsPage}>
        {t("LIMITS.SEE_PAGE")}
      </button>
    </p>
  );
};

/** Limits of one function: the largest request body (bytes) and how many calls a minute it takes. Empty = the default. */
export const LimitsSection = ({ settings, onChange }: Readonly<Pick<ISettingsSectionProps, "settings" | "onChange">>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const limits = useFnRules().functionLimits;
  const patch = (key: keyof Pick<IFunctionSettings, "bodyLimitBytes" | "rateLimitPerMinute">) => (value: number | undefined) => onChange({ [key]: value });
  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.LIMITS")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.LIMITS_HINT")}</p>
      <ProjectMaxHint />
      <LimitField
        id="se-limit-body"
        label={t("SETTINGS_TAB.LIMIT_BODY")}
        hint={t("SETTINGS_TAB.LIMIT_BODY_HINT", { bytes: formatUiNumber(DEFAULT_BODY_LIMIT_BYTES) })}
        unit={t("SETTINGS_TAB.LIMIT_BYTES")}
        value={settings.bodyLimitBytes}
        max={limits.maxBodyLimitBytes}
        onSave={patch("bodyLimitBytes")}
      />
      <LimitField
        id="se-limit-rate"
        label={t("SETTINGS_TAB.LIMIT_RATE")}
        hint={t("SETTINGS_TAB.LIMIT_RATE_HINT")}
        unit={t("SETTINGS_TAB.LIMIT_PER_MINUTE")}
        value={settings.rateLimitPerMinute}
        max={limits.maxRateLimitPerMinute}
        onSave={patch("rateLimitPerMinute")}
      />
    </div>
  );
};
