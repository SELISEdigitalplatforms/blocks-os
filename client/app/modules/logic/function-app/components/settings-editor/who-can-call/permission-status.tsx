import { CircleCheck, Copy, Info } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { PrivateKind } from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import type { CreateFailure } from "@/modules/logic/function-app/components/settings-editor/who-can-call/use-private-access";
import type { IFoundPermission } from "@/modules/logic/function-app/services/function-permission.service";

export interface IPermissionStatusProps {
  kind: PrivateKind;
  resource: string | undefined;
  /** The IAM lookup: undefined while it loads (or when there is no resource). */
  found: IFoundPermission | null | undefined;
  lookupFailed: boolean;
  isCreating: boolean;
  failure: CreateFailure | null;
  readOnly: boolean;
  onRetry: () => void;
}

const copyName = async (text: string, done: string, failed: string) => {
  try {
    await navigator.clipboard.writeText(text);
    showSuccessToast({ description: done });
  } catch {
    showErrorToast({ errors: failed });
  }
};

/** The [Retry] / [Create] button, or why this user cannot create (no IAM permission rights). */
const CreateAction = ({ label, props }: Readonly<{ label: string; props: IPermissionStatusProps }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (props.readOnly || props.failure === "forbidden")
    return <span className="se-hint se-warn" data-testid="permission-read-only">{t("WHO_CAN_CALL.NO_RIGHTS")}</span>;
  return (
    <button type="button" className="se-btn" disabled={props.isCreating} onClick={props.onRetry}>
      {props.isCreating ? t("WHO_CAN_CALL.CREATING") : label}
    </button>
  );
};

const Missing = ({ props, label }: Readonly<{ props: IPermissionStatusProps; label: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="se-status se-row flex-wrap" data-status="missing" data-testid="access-status">
      <Info size={13} aria-hidden />
      <span>{t("WHO_CAN_CALL.NOT_IN_IAM")}</span>
      <CreateAction label={label} props={props} />
      {props.failure === "failed" && <span className="se-hint se-err">{t("WHO_CAN_CALL.CREATE_FAILED")}</span>}
    </div>
  );
};

/** In IAM / checking / not in IAM, under the permission name. */
const ResourceState = (props: Readonly<IPermissionStatusProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (props.lookupFailed)
    return (
      <div className="se-status" data-status="error" data-testid="access-status">
        <Info size={13} aria-hidden />
        <span>{t("WHO_CAN_CALL.STATUS_ERROR")}</span>
      </div>
    );
  if (props.found === undefined)
    return (
      <div className="se-status" data-status="loading" data-testid="access-status">
        <Info size={13} aria-hidden />
        <span>{t("WHO_CAN_CALL.STATUS_LOADING")}</span>
      </div>
    );
  if (props.found === null) return <Missing props={props} label={props.failure ? t("WHO_CAN_CALL.RETRY") : t("WHO_CAN_CALL.CREATE")} />;
  return (
    <>
      {props.found.description && <span className="se-hint">{props.found.description}</span>}
      <div className="se-status" data-status="live" data-testid="access-status">
        <CircleCheck size={13} aria-hidden className="se-ok" />
        <span>{t("WHO_CAN_CALL.IN_IAM")}</span>
      </div>
    </>
  );
};

/** The permission row of a Private function: its name (copy), description and whether IAM has it. */
export const PermissionStatus = (props: Readonly<IPermissionStatusProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (props.kind === "legacy-rules")
    return (
      <div className="se-field">
        <span className="se-hint se-warn" data-testid="legacy-rules">{t("WHO_CAN_CALL.LEGACY_RULES")}</span>
        <div className="se-row">
          <CreateAction label={t("WHO_CAN_CALL.CREATE_PERMISSION")} props={props} />
        </div>
        {props.failure === "failed" && <span className="se-hint se-err">{t("WHO_CAN_CALL.CREATE_FAILED")}</span>}
      </div>
    );
  if (props.kind === "none" || !props.resource) {
    const label = props.failure ? t("WHO_CAN_CALL.RETRY") : t("WHO_CAN_CALL.CREATE");
    return props.isCreating ? (
      <div className="se-status" data-status="creating" data-testid="access-status">
        <Info size={13} aria-hidden />
        <span>{t("WHO_CAN_CALL.CREATING")}</span>
      </div>
    ) : (
      <Missing props={props} label={label} />
    );
  }
  const resource = props.resource;
  return (
    <div className="se-field">
      <span className="se-label">{t("WHO_CAN_CALL.PERMISSION")}</span>
      <div className="se-row">
        <span className="se-mono" data-testid="permission-name">{resource}</span>
        <button
          type="button"
          className="se-icon-btn"
          aria-label={t("WHO_CAN_CALL.COPY_NAME")}
          title={t("WHO_CAN_CALL.COPY_NAME")}
          onClick={() => copyName(resource, t("TRIGGER.COPIED"), t("TRIGGER.COPY_FAILED"))}
        >
          <Copy size={14} aria-hidden />
        </button>
      </div>
      <ResourceState {...props} />
    </div>
  );
};
