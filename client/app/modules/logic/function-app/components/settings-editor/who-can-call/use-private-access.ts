import { useEffect, useRef, useState } from "react";
import { useSystemOnlyReason } from "@blocks-idp/iam/hooks/use-grant-scope";
import {
  callerModeOf,
  privateKindOf,
  resourceOf,
  setPrivateResource,
  setPublic,
  type CallerMode,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import {
  rememberResource,
  rememberedResource,
  useCreateFunctionPermission,
} from "@/modules/logic/function-app/hooks/use-function-permission";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const FORBIDDEN = 403;

/** Why the last create failed: no IAM rights (403) or anything else (network, IAM refused). */
export type CreateFailure = "forbidden" | "failed";

interface IPrivateAccessInput {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

const failureOf = (error: unknown): CreateFailure =>
  (error as { status?: unknown } | null)?.status === FORBIDDEN ? "forbidden" : "failed";

/**
 * Public / Private and the function's IAM permission. Writes only on a click: switching to Private creates the
 * permission (or reuses the one this session saw) and saves `access.resource` in the draft; Retry / Create try again.
 * A create that ends after the user went back to Public is remembered, not saved.
 */
export const usePrivateAccess = ({ functionId, settings, onChange }: IPrivateAccessInput) => {
  const create = useCreateFunctionPermission();
  const readOnly = useSystemOnlyReason() !== undefined;
  const [failure, setFailure] = useState<CreateFailure | null>(null);
  const latest = useRef(settings);
  useEffect(() => {
    latest.current = settings;
  });

  const ensure = async (existing?: string) => {
    setFailure(null);
    try {
      const resource = await create.mutateAsync({ functionId, existing });
      if (callerModeOf(latest.current) === "private") onChange(setPrivateResource(resource));
    } catch (error) {
      setFailure(failureOf(error));
    }
  };

  const choose = (mode: CallerMode) => {
    if (mode === callerModeOf(settings)) return;
    if (mode === "public") {
      const resource = resourceOf(settings);
      if (resource) rememberResource(functionId, resource);
      onChange(setPublic());
      return;
    }
    const known = rememberedResource(functionId);
    if (known) {
      onChange(setPrivateResource(known));
      return;
    }
    onChange({ visibility: "private" });
    if (!readOnly) ensure().catch(() => undefined);
  };

  /** Retry (a saved resource IAM lacks, or a failed create) or Create (no permission yet, old rules). */
  const retry = () => {
    const existing = privateKindOf(settings) === "resource" ? resourceOf(settings) : rememberedResource(functionId);
    ensure(existing).catch(() => undefined);
  };

  return { mode: callerModeOf(settings), choose, retry, isCreating: create.isPending, failure, readOnly };
};
