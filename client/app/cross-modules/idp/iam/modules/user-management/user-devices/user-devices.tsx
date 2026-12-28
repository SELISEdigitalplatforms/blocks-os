import { useGetUserById } from "@blocks-idp/iam/hooks/use-user";
import { useUserManageability } from "@blocks-idp/iam/hooks/use-user-manageability";
import { SessionListCard } from "@blocks-idp/iam/security/components/session-list-card";
import { SignOutAllSessions } from "@blocks-idp/iam/security/components/sign-out-all-sessions";
import { getCannotManageUserTooltip } from "@blocks-idp/iam/utils/grant-scope";

type DevicesProps = {
  id: string;
  projectKey: string;
};

export const UserDevices = ({ id, projectKey }: DevicesProps) => {
  const { data } = useGetUserById({ id, projectKey });
  const { canManage } = useUserManageability();
  // Signing a user out is a write on that user (rule R3).
  const readOnlyReason = canManage(data?.data) ? undefined : getCannotManageUserTooltip();
  return (
    <div className="flex h-full min-h-0 flex-col gap-2">
      {/* Keyed by person, so a typed reason never carries over to another person. */}
      <SignOutAllSessions key={id} userId={id} user={data?.data} readOnlyReason={readOnlyReason} />
      <div className="min-h-0 flex-1">
        <SessionListCard showSignOut userId={id} readOnlyReason={readOnlyReason} />
      </div>
    </div>
  );
};
