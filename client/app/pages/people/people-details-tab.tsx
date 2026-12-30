import type { PeopleDetails } from "@/models/people";
import { Card } from "@/components/ui-kits/card/card";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button";
import { checkValidDate, formatFullDate } from "@/lib/utils";
import { getUserDisplayName, getUserInitials } from "@blocks-idp/iam/utils/user-display-name";
import { useT } from "@seliseblocks/genesis-os";

export const PeopleDetailsTab = ({
  member,
  projectRole,
}: {
  /** The People/Gets row's details: the console cannot read the IAM user at project level. */
  member?: PeopleDetails;
  projectRole?: "Owner" | "Contributor";
}) => {
  const { t } = useT("os.people");
  const fullName = getUserDisplayName(member);

  return (
    <Card className="overflow-hidden p-0">
      <div className="w-full border-b bg-card px-5 py-5 sm:px-6">
        <div className="grid grid-cols-1 gap-5 sm:grid-cols-2 md:grid-cols-[minmax(0,1.5fr)_minmax(11rem,1fr)_minmax(11rem,1fr)] md:items-center">
          <div className="flex min-w-0 items-center gap-4 sm:col-span-2 md:col-span-1">
            <div className="relative flex h-20 w-20 shrink-0 items-center justify-center overflow-hidden rounded-full border-4 border-background bg-blocks-primary-100 text-xl font-semibold text-blocks-primary-700 shadow-xs">
              {member?.profileImageUrl ? (
                <img
                  src={member.profileImageUrl}
                  alt={t("PEOPLE_DETAILS_TAB.PROFILE", {
                    fullName: fullName || t("PEOPLE_DETAILS_TAB.MEMBER"),
                  })}
                  className="h-full w-full object-cover"
                />
              ) : (
                <span aria-label={t("PEOPLE_DETAILS_TAB.PROFILE_INITIALS")}>
                  {getUserInitials(member)}
                </span>
              )}
            </div>
            <div className="min-w-0">
              {member?.email ? (
                <CopyToClipboardButton textToCopy={member.email}>
                  <span className="truncate text-sm font-medium text-high-emphasis">
                    {member.email}
                  </span>
                </CopyToClipboardButton>
              ) : (
                <span className="text-sm text-medium-emphasis">
                  {t("PEOPLE_DETAILS_TAB.CONTACT_INFORMATION_UNAVAILABLE")}
                </span>
              )}
              <p className="mt-1 text-sm text-medium-emphasis">
                <span className="mr-1.5">{t("PEOPLE_DETAILS_TAB.ROLE")}</span>
                <span className="font-medium text-high-emphasis">
                  {projectRole === "Owner"
                    ? t("PEOPLE_DETAILS_TAB.OWNER")
                    : t("PEOPLE_DETAILS_TAB.CONTRIBUTOR")}
                </span>
              </p>
            </div>
          </div>

          <div className="border-t pt-4 sm:border-t-0 sm:pt-0 md:border-l md:pl-6">
            <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">
              {t("PEOPLE_DETAILS_TAB.LATEST_LOGIN")}
            </p>
            <p className="mt-1.5 text-sm font-medium text-high-emphasis">
              {member?.lastLoggedInTime && checkValidDate(member.lastLoggedInTime)
                ? formatFullDate(new Date(member.lastLoggedInTime))
                : "-"}
            </p>
          </div>
          <div className="border-t pt-4 sm:border-t-0 sm:pt-0 md:border-l md:pl-6">
            <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">
              {t("PEOPLE_DETAILS_TAB.JOINED")}
            </p>
            <p className="mt-1.5 text-sm font-medium text-high-emphasis">
              {member?.createdDate && checkValidDate(member.createdDate)
                ? formatFullDate(new Date(member.createdDate))
                : "-"}
            </p>
          </div>
        </div>
      </div>
    </Card>
  );
};
