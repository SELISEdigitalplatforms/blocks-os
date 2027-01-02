import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { useState } from "react";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { Switch } from "@/components/ui-kits/switch/switch";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import {
  useGetTenantLoginPolicy,
  useSaveTenantLoginPolicy,
} from "@blocks-idp/authentication/hooks/use-login-policy";
import type { ITenantLoginPolicy } from "@blocks-idp/authentication/models/login-policy.model";
import {
  getLoginPolicyLockedMessage,
  locksEveryone,
} from "@blocks-idp/authentication/utils/login-policy.util";
import { ConfigErrorState } from "@blocks-idp/settings/components/config-error-state";
import { SETTINGS_FORM_LAYOUT } from "@blocks-idp/settings/constants/settings-form-layout";
import { useCan } from "@/lib/feature-access/feature-access-context";

type PolicyKey = keyof ITenantLoginPolicy;

type PolicyRow = { key: PolicyKey; labelKey: string; hintKey: string };

const PLACE_ROWS: PolicyRow[] = [
  {
    key: "allowEmbedded",
    labelKey: "SIGN_IN_METHODS_CARD.EMBEDDED_LOGIN",
    hintKey: "SIGN_IN_METHODS_CARD.EMBEDDED_LOGIN_HINT",
  },
  {
    key: "allowOidc",
    labelKey: "SIGN_IN_METHODS_CARD.OIDC_LOGIN",
    hintKey: "SIGN_IN_METHODS_CARD.OIDC_LOGIN_HINT",
  },
];

const METHOD_ROWS: PolicyRow[] = [
  { key: "allowPassword", labelKey: "SIGN_IN_METHODS_CARD.PASSWORD", hintKey: "" },
  {
    key: "allowSocial",
    labelKey: "SIGN_IN_METHODS_CARD.SOCIAL",
    hintKey: "SIGN_IN_METHODS_CARD.SOCIAL_HINT",
  },
  {
    key: "allowEmailOtp",
    labelKey: "SIGN_IN_METHODS_CARD.EMAIL_CODE",
    hintKey: "SIGN_IN_METHODS_CARD.EMAIL_CODE_HINT",
  },
];

type ToggleRowProps = {
  label: string;
  hint: string;
  checked: boolean;
  disabled: boolean;
  onChange: (checked: boolean) => void;
};

const ToggleRow = ({ label, hint, checked, disabled, onChange }: Readonly<ToggleRowProps>) => (
  <div className={SETTINGS_FORM_LAYOUT.toggleRow}>
    <div className={SETTINGS_FORM_LAYOUT.toggleLabelGroup}>
      <p className={SETTINGS_FORM_LAYOUT.toggleTitle}>{label}</p>
      {hint ? <p className={SETTINGS_FORM_LAYOUT.toggleDescription}>{hint}</p> : null}
    </div>
    <Switch checked={checked} onCheckedChange={onChange} disabled={disabled} aria-label={label} />
  </div>
);

type ToggleGroupProps = {
  title: string;
  rows: PolicyRow[];
  policy: ITenantLoginPolicy;
  disabled: boolean;
  onChange: (key: PolicyKey, checked: boolean) => void;
};

const ToggleGroup = ({ title, rows, policy, disabled, onChange }: Readonly<ToggleGroupProps>) => {
  const { t } = useT("os.idp.settings");
  return (
    <div className="space-y-3">
      <p className={SETTINGS_FORM_LAYOUT.overviewMetaLabel}>{title}</p>
      {rows.map((row) => (
        <ToggleRow
          key={row.key}
          label={t(row.labelKey)}
          hint={row.hintKey ? t(row.hintKey) : ""}
          checked={policy[row.key]}
          disabled={disabled}
          onChange={(checked) => onChange(row.key, checked)}
        />
      ))}
    </div>
  );
};

type SignInMethodsFormProps = {
  saved: ITenantLoginPolicy;
  changes: Partial<ITenantLoginPolicy>;
  onChange: (key: PolicyKey, checked: boolean) => void;
  onSaved: () => void;
};

const SignInMethodsForm = ({
  saved,
  changes,
  onChange,
  onSaved,
}: Readonly<SignInMethodsFormProps>) => {
  const { t } = useT("os.idp.settings");
  const canManage = useCan()("iam-settings", "manage");
  const { mutateAsync, isPending } = useSaveTenantLoginPolicy();
  // The latest stored values with the admin's own changes on top (os#660 §6.3.2).
  const policy: ITenantLoginPolicy = { ...saved, ...changes };
  const locked = locksEveryone(policy);
  // IAM refuses an email code sign-in outside the app's own form, so this only warns (D5).
  const emailCodeNeedsEmbedded = policy.allowEmailOtp && !policy.allowEmbedded;

  const handleSave = async () => {
    if (locked) return;
    try {
      const result = await mutateAsync(changes);
      if (result.status === "saved") {
        onSaved();
        showSuccessToast({ description: t("SIGN_IN_METHODS_CARD.UPDATED") });
      } else if (result.status === "not-loaded") {
        showErrorToast({ errors: t("SIGN_IN_METHODS_CARD.LATEST_NOT_LOADED") });
      } else if (result.status === "refused") {
        showErrorToast({ errors: result.errors ?? t("SIGN_IN_METHODS_CARD.SOMETHING_WENT_WRONG") });
      }
      // "locked": the card now shows the latest values, so its existing warning says why.
    } catch (error) {
      if (isErrorWithErrors(error)) {
        showErrorToast({ errors: error.errors });
        return;
      }
      showErrorToast({ errors: t("SIGN_IN_METHODS_CARD.SOMETHING_WENT_WRONG") });
    }
  };

  return (
    <Card className="space-y-5 p-4 sm:p-6">
      <div className="space-y-1">
        <h3 className={SETTINGS_FORM_LAYOUT.sectionTitle}>{t("SIGN_IN_METHODS_CARD.TITLE")}</h3>
        <p className={SETTINGS_FORM_LAYOUT.fieldDescription}>
          {t("SIGN_IN_METHODS_CARD.DESCRIPTION")}
        </p>
      </div>
      <ToggleGroup
        title={t("SIGN_IN_METHODS_CARD.WHERE")}
        rows={PLACE_ROWS}
        policy={policy}
        disabled={isPending}
        onChange={onChange}
      />
      <ToggleGroup
        title={t("SIGN_IN_METHODS_CARD.HOW")}
        rows={METHOD_ROWS}
        policy={policy}
        disabled={isPending}
        onChange={onChange}
      />
      <p className={SETTINGS_FORM_LAYOUT.fieldDescription}>
        {t("SIGN_IN_METHODS_CARD.TURN_OFF_NOTE")}
      </p>
      {emailCodeNeedsEmbedded && (
        <p className="text-sm text-warning-700" role="alert">
          {t("SIGN_IN_METHODS_CARD.EMAIL_CODE_NEEDS_EMBEDDED")}
        </p>
      )}
      {locked && (
        <p className="text-sm text-warning-700" role="alert">
          {getLoginPolicyLockedMessage()}
        </p>
      )}
      {canManage && (
        <div className="flex justify-end">
          <Button size="sm" type="button" disabled={locked || isPending} onClick={handleSave}>
            {t("common:SAVE")}
          </Button>
        </div>
      )}
    </Card>
  );
};

/**
 * Reads the stored policy and holds the admin's changes in the same component, so no render can
 * pair old stored values with changes that were already dropped (os#660 §6.3.2).
 */
const SignInMethodsPanel = () => {
  const { data, isPending } = useGetTenantLoginPolicy();
  const [changes, setChanges] = useState<Partial<ITenantLoginPolicy>>({});
  const saved = data?.loginPolicy;

  // A switch set back to the stored value is no change, so it follows later values again.
  const handleChange = (key: PolicyKey, checked: boolean) =>
    setChanges((current) => {
      const next = { ...current };
      delete next[key];
      if (saved?.[key] !== checked) next[key] = checked;
      return next;
    });

  if (isPending) return null;
  // A later read that fails keeps the last values; only no values at all is an error.
  if (!saved) return <ConfigErrorState />;

  return (
    <SignInMethodsForm
      saved={saved}
      changes={changes}
      onChange={handleChange}
      onSaved={() => setChanges({})}
    />
  );
};

/** Project sign-in rules: where users may sign in, and with which method. */
export const SignInMethodsCard = () => {
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  // One form state per project.
  return <SignInMethodsPanel key={tenantId} />;
};
