import { useEffect, useRef, useState } from "react";
import { useSystemOnlyReason } from "@blocks-idp/iam/hooks/use-grant-scope";
import {
  callerModeOf,
  privateKindOf,
  resourceOf,
  setPrivateResource,
  setPublic,
  setSignedIn,
  type CallerMode,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import {
  rememberResource,
  rememberedResource,
  useCreateFunctionPermission,
} from "@/modules/logic/function-app/hooks/use-function-permission";
import { isNoRightsError } from "@/modules/logic/function-app/services/function-permission.service";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

/** Why the last create failed: no IAM rights (401/403, no Retry) or anything else (network, 5xx, IAM refused: Retry). */
export type CreateFailure = "forbidden" | "failed";

interface IPrivateAccessInput {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

const failureOf = (error: unknown): CreateFailure => (isNoRightsError(error) ? "forbidden" : "failed");

/**
 * Public / Signed-in / Restricted (stored as private) and the function's IAM permission. Writes only on a click: switching to Private creates the
 * permission (or reuses the name the settings keep) and saves `access.resource` in the draft; Retry / Create try
 * again. A create that ends after the user went back to Public keeps the name in the Public settings.
 * Without IAM permission rights, Private cannot be chosen when there is no name to reuse (`blocked`).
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
      onChange(callerModeOf(latest.current) === "private" ? setPrivateResource(resource) : { access: { resource } });
    } catch (error) {
      setFailure(failureOf(error));
    }
  };

  const choose = (mode: CallerMode) => {
    if (mode === callerModeOf(settings)) return;
    if (mode !== "private") {
      const resource = resourceOf(settings);
      if (resource) rememberResource(functionId, resource);
      onChange(mode === "public" ? setPublic(settings) : setSignedIn(settings));
      return;
    }
    const known = resourceOf(settings) ?? rememberedResource(functionId);
    if (known) {
      onChange(setPrivateResource(known));
      return;
    }
    onChange({ visibility: "private" });
    if (!readOnly) ensure().catch(() => undefined);
  };

  /** Retry (a saved resource IAM lacks, or a failed create) or Create (no permission yet, old rules). */
  const retry = () => {
    const existing = resourceOf(settings) ?? (privateKindOf(settings) === "none" ? rememberedResource(functionId) : undefined);
    ensure(existing).catch(() => undefined);
  };

  const blocked = readOnly && callerModeOf(settings) !== "private" && !resourceOf(settings) && !rememberedResource(functionId);

  return { mode: callerModeOf(settings), choose, retry, isCreating: create.isPending, failure, readOnly, blocked };
};
