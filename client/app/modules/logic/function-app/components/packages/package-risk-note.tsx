import { AlertTriangle, Ban } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { isBlocked, warningText, type IPackageWarning } from "@/modules/logic/function-app/utils/package-risk";

interface IPackageRiskNoteProps {
  warning: IPackageWarning | null;
  /** Switches to the version without the issue ("Use X"); no button when absent. */
  onUse?: (version: string) => void;
  disabled?: boolean;
}

/** One line under a package: "Known high-risk issue — use X" (with a Use button) or "License not allowed here". */
export const PackageRiskNote = ({ warning, onUse, disabled }: Readonly<IPackageRiskNoteProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!warning) return null;
  const blocked = isBlocked(warning);
  const Icon = blocked ? Ban : AlertTriangle;
  const fixed = warning.fixedVersion;
  return (
    <p className={`flex items-center gap-1.5 text-xs ${blocked ? "text-error" : "text-warning-800"}`} data-testid="package-risk-note">
      <Icon className="h-3 w-3 shrink-0" aria-hidden="true" />
      <span className="flex-1">{warningText(warning, t)}</span>
      {fixed && onUse && (
        <button type="button" className="se-btn" disabled={disabled} onClick={() => onUse(fixed)}>
          <span>{t("SECURITY.USE_VERSION", { version: fixed })}</span>
        </button>
      )}
    </p>
  );
};

/** A small dot next to an installed package that has a warning; the text is in the tooltip and for screen readers. */
export const PackageRiskDot = ({ name, warning }: Readonly<{ name: string; warning: IPackageWarning | null }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!warning) return null;
  const text = t("SECURITY.RISK_DOT", { name, warning: warningText(warning, t) });
  return (
    <span className="inline-flex items-center" title={text}>
      <span className={`h-2 w-2 rounded-full ${isBlocked(warning) ? "bg-error" : "bg-warning"}`} aria-hidden="true" />
      <span className="sr-only">{text}</span>
    </span>
  );
};
