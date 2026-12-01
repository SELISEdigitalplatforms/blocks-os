import { useDashboardTranslations } from "@/pages/dashboard/use-dashboard-translations";
import { GitBranch } from "lucide-react";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import type { IProject } from "@/models/project.model";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { getProjectCreator } from "@/services/project-creator.service";
import { useImpersonateStore } from "@seliseblocks/genesis-os";
import { useAuthStore, useUserStore } from "@seliseblocks/genesis-os/store";
import { useQuery } from "@tanstack/react-query";
import { getUserDisplayName } from "@blocks-idp/iam/utils/user-display-name";

type ProjectMetadataProps = Pick<
  IProject,
  "environment" | "createdBy" | "createdDate" | "lastUpdatedDate"
>;

export const ProjectMetadata = ({
  environment,
  createdBy,
  createdDate,
  lastUpdatedDate,
}: ProjectMetadataProps) => {
  const { t } = useDashboardTranslations();
  const { originalTenantId } = useImpersonateStore();
  const { userDetails } = useUserStore();
  const { user } = useAuthStore();
  const normalizeUserId = (id?: string) => id?.replace(/^blocks\|/, "");
  const profileMatches = Boolean(
    createdBy &&
    normalizeUserId(userDetails?.itemId || userDetails?.sub) === normalizeUserId(createdBy),
  );
  const signedInCreator = Boolean(
    createdBy && normalizeUserId(user?.sub) === normalizeUserId(createdBy),
  );
  const profileName = profileMatches ? getUserDisplayName(userDetails) : "-";
  const sessionName = signedInCreator ? user?.name?.trim() || getUserDisplayName(user) : "-";
  const cachedName = profileName !== "-" ? profileName : sessionName;
  const hasCachedName = cachedName !== "-";
  const consoleTenantId = originalTenantId || getRuntimeEnv("BLOCKS_X_BLOCKS_KEY");
  const { data: creator, isLoading } = useQuery({
    queryKey: ["project-creator", consoleTenantId, createdBy],
    queryFn: () => getProjectCreator(createdBy, consoleTenantId),
    enabled: Boolean(createdBy && consoleTenantId && !hasCachedName),
    retry: false,
    staleTime: 5 * 60 * 1000,
  });
  const displayName = hasCachedName ? cachedName : getUserDisplayName(creator);
  const creatorEmail = profileMatches
    ? userDetails?.email
    : signedInCreator
      ? user?.email
      : creator?.email;
  const branchName = environment === "prod" ? "main" : environment;

  return (
    <dl className="w-full divide-y divide-border/60">
      <div className="flex min-w-0 items-start justify-between gap-4 py-2.5">
        <dt className="shrink-0 text-[13px] text-muted-foreground">{t("CONSOLE.BRANCH_NAME")}</dt>
        <dd className="flex min-w-0 items-center justify-end gap-1.5 font-mono text-[13px] font-medium text-high-emphasis">
          <GitBranch className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
          <span className="break-all">{branchName || "—"}</span>
        </dd>
      </div>
      <div className="flex min-w-0 items-start justify-between gap-4 py-2.5">
        <dt className="shrink-0 text-[13px] text-muted-foreground">{t("CONSOLE.CREATED_BY")}</dt>
        <dd className="min-w-0 text-right text-[13px] font-medium text-high-emphasis">
          {isLoading && !hasCachedName ? (
            <Skeleton className="h-5 w-24 max-w-full" aria-label={t("CONSOLE.LOADING_CREATOR")} />
          ) : (
            <span className="block break-words" title={creatorEmail || createdBy || undefined}>
              {displayName === "-" ? t("CONSOLE.UNAVAILABLE") : displayName}
            </span>
          )}
        </dd>
      </div>
      <div className="flex min-w-0 items-start justify-between gap-4 py-2.5">
        <dt className="shrink-0 text-[13px] text-muted-foreground">{t("CONSOLE.CREATED")}</dt>
        <dd className="text-right">
          <MetadataDate value={createdDate} />
        </dd>
      </div>
      <div className="flex min-w-0 items-start justify-between gap-4 py-2.5">
        <dt className="shrink-0 text-[13px] text-muted-foreground">{t("CONSOLE.LAST_UPDATED")}</dt>
        <dd className="text-right">
          <MetadataDate value={lastUpdatedDate} />
        </dd>
      </div>
    </dl>
  );
};

/** The same four cells, labels in place, while the project itself is still loading. */
export const ProjectMetadataSkeleton = () => {
  const { t } = useDashboardTranslations();
  return (
    <dl className="w-full divide-y divide-border/60">
      {[
        t("CONSOLE.BRANCH_NAME"),
        t("CONSOLE.CREATED_BY"),
        t("CONSOLE.CREATED"),
        t("CONSOLE.LAST_UPDATED"),
      ].map((label, index) => (
        <div key={label} className="flex min-w-0 items-start justify-between gap-4 py-2.5">
          <dt className="shrink-0 text-[13px] text-muted-foreground">{label}</dt>
          <dd className="flex flex-col items-end space-y-1">
            <Skeleton className="h-5 w-24 max-w-full" />
            {/* The two dates carry a second line, the time. */}
            {index >= 2 && <Skeleton className="h-4 w-16 max-w-full" />}
          </dd>
        </div>
      ))}
    </dl>
  );
};

const MetadataDate = ({ value }: { value?: string }) => {
  const { language } = useDashboardTranslations();
  const date = value ? new Date(value) : null;
  if (!date || Number.isNaN(date.getTime())) {
    return <span className="text-[13px] text-muted-foreground">—</span>;
  }

  return (
    <time dateTime={value} title={date.toLocaleString(language)} className="block space-y-1">
      <span className="block text-[13px] font-medium text-high-emphasis">
        {date.toLocaleDateString(language, { month: "short", day: "numeric", year: "numeric" })}
      </span>
      <span className="block text-xs text-muted-foreground">
        {date.toLocaleTimeString(language, {
          hour: "numeric",
          minute: "2-digit",
          timeZoneName: "short",
        })}
      </span>
    </time>
  );
};
