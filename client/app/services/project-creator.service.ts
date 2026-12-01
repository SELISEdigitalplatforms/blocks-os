import { externalClient } from "@/lib/http-client";
import type { UserNameFields } from "@blocks-idp/iam/utils/user-display-name";

const iamClient = externalClient("iam");

type CreatorResponse = UserNameFields | { data: UserNameFields | null } | null;

/** Read the creator's profile using the IAM host and original tenant. */
export async function getProjectCreator(
  userId: string,
  consoleTenantId: string,
): Promise<UserNameFields | null> {
  const response = await iamClient.get<CreatorResponse>(
    `/api/iam/users/${encodeURIComponent(userId)}`,
    { "X-Blocks-Key": consoleTenantId },
    { withCredentials: true },
  );
  // This card needs a name only; do not require organization/role fields to render a profile.
  return response && "data" in response ? response.data : response;
}
