import { AlertTriangle, Lock } from "lucide-react";
import { Link, Navigate, Outlet, useLocation, useParams } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import { AppLoadingSpinner } from "@seliseblocks/genesis-os/components";
import { Button } from "@/components/ui-kits/button/button";
import { EmptyState } from "@/components/ui-kits/empty-state/empty-state";
import { environmentOptions } from "@/constants/environment-options";
import { navigationMenus, platformAdminMenus } from "@/constants/navigation-menus";
import { useFeatureAccess } from "@/lib/feature-access/feature-access-context";
import {
  leafMenus,
  menuNameForFeature,
  menusForAccess,
  scopedPath,
} from "@/lib/feature-access/menu-access";
import {
  environmentRelativePath,
  featureForPage,
  isGroupRedirect,
} from "@/lib/feature-access/page-features";
import { canOpenPage, operationsForPage } from "@/lib/feature-access/page-operations";
import type { Menu } from "@/models/menu-models";

const I18N_MODULE = "os.shared";
const CONSOLE_PATH = "/app/console";
const ALL_MENUS: Menu[] = [...navigationMenus, ...platformAdminMenus];

/** The environment's display name ("Production"), from the environment type. */
const environmentLabel = (environment: string | null) =>
  environmentOptions.find((option) => option.value === environment)?.label ?? environment ?? "";

/** The first page the member can open, in sidebar order, under an optional address start. */
const firstOpenMenu = (holdsAny: (feature: string) => boolean, under?: string) =>
  leafMenus(menusForAccess(ALL_MENUS, holdsAny)).find(
    (menu) =>
      menu.feature &&
      !menu.path.startsWith("/app/project/") &&
      (!under || menu.path.startsWith(`/app/${under}/`)),
  );

interface NoAccessProps {
  menuName: string;
  environment: string;
  ownerName: string | null;
  itemId: string;
  holdsAny: (feature: string) => boolean;
}

/** "You don't have access to Roles" with the owner's name and a way out (H14). */
export const NoAccessPage = ({
  menuName,
  environment,
  ownerName,
  itemId,
  holdsAny,
}: NoAccessProps) => {
  const { t } = useT(I18N_MODULE);
  const first = firstOpenMenu(holdsAny);
  const description = ownerName
    ? t("FEATURE_ACCESS.OWNER_CAN_GIVE_ACCESS", { owner: ownerName, menu: menuName, environment })
    : t("FEATURE_ACCESS.PROJECT_OWNER_CAN_GIVE_ACCESS", { menu: menuName, environment });

  return (
    <main className="flex min-w-0 flex-1 flex-col p-6">
      <EmptyState
        icon={Lock}
        title={t("FEATURE_ACCESS.NO_ACCESS_TO", { menu: menuName })}
        description={description}
        action={
          <div className="flex flex-wrap justify-center gap-2">
            {first && (
              <Button asChild>
                <Link to={scopedPath(first.path, itemId)}>
                  {t("FEATURE_ACCESS.GO_TO", { menu: first.name })}
                </Link>
              </Button>
            )}
            <Button asChild variant="outline">
              <Link to={CONSOLE_PATH}>{t("FEATURE_ACCESS.GO_TO_CONSOLE")}</Link>
            </Button>
          </div>
        }
      />
    </main>
  );
};

/** "Your access could not be loaded" with "Try again" (C10). Nothing is guessed. */
export const AccessLoadError = ({ onRetry }: { onRetry: () => void }) => {
  const { t } = useT(I18N_MODULE);
  return (
    <main className="flex min-w-0 flex-1 flex-col p-6">
      <EmptyState
        icon={AlertTriangle}
        title={t("FEATURE_ACCESS.COULD_NOT_LOAD_ACCESS")}
        description={t("FEATURE_ACCESS.TRY_AGAIN_IN_A_MOMENT")}
        descriptionRole="alert"
        action={<Button onClick={onRetry}>{t("FEATURE_ACCESS.TRY_AGAIN")}</Button>}
      />
    </main>
  );
};

/** On Overview, for a member who holds no menu in this environment yet (C14). */
const NoMenusHint = ({
  environment,
  ownerName,
}: {
  environment: string;
  ownerName: string | null;
}) => {
  const { t } = useT(I18N_MODULE);
  return (
    <output className="mx-6 mt-6 block rounded-lg border border-l-[3px] border-l-warning-500 bg-surface p-3 text-sm">
      {ownerName
        ? t("FEATURE_ACCESS.NO_MENUS_YET_OWNER", { environment, owner: ownerName })
        : t("FEATURE_ACCESS.NO_MENUS_YET", { environment })}
    </output>
  );
};

/**
 * The menu name the page without access shows, or null when the page opens: the menu is not held,
 * or the page of one mail or one user lacks its own operation (SPEC38 §4, C15, C16).
 */
const refusedMenuName = (
  feature: string,
  relative: string,
  access: {
    holdsAny: (feature: string) => boolean;
    can: (feature: string, operation?: string) => boolean;
  },
  t: (key: string) => string,
): string | null => {
  if (!access.holdsAny(feature)) return menuNameForFeature(ALL_MENUS, feature) ?? feature;
  const pageRule = operationsForPage(relative);
  return pageRule && !canOpenPage(pageRule, access.can) ? t(pageRule.nameKey) : null;
};

/**
 * Wraps every page of an environment. A page whose menu the member does not hold is replaced by
 * the page without access before it mounts, so none of its requests is sent (C9). Pages that are
 * always open (Overview, AI Credits, profile, unlisted) render as before. An owner passes through.
 */
export const EnvironmentFeatureGuard = () => {
  const { t } = useT(I18N_MODULE);
  const { itemId = "" } = useParams();
  const { pathname } = useLocation();
  const access = useFeatureAccess();
  const relative = environmentRelativePath(pathname, itemId) ?? "";
  const feature = featureForPage(relative);
  const environmentName = environmentLabel(access.environment);

  if (!access.isOwner && isGroupRedirect(relative)) {
    if (access.status === "loading") return <AppLoadingSpinner />;
    if (access.status === "error") return <AccessLoadError onRetry={access.retry} />;
    const first = firstOpenMenu(access.holdsAny, relative);
    if (first) return <Navigate to={scopedPath(first.path, itemId)} replace />;
    const group = ALL_MENUS.find(
      (menu) => menu.type === "menu" && menu.path === `/app/${relative}`,
    );
    return (
      <NoAccessPage
        menuName={group?.type === "menu" ? group.name : relative}
        environment={environmentName}
        ownerName={access.ownerName}
        itemId={itemId}
        holdsAny={access.holdsAny}
      />
    );
  }

  if (!feature) {
    const showHint =
      relative === "dashboard" &&
      access.status === "ready" &&
      !access.isOwner &&
      !access.hasAnyMenu;
    return (
      <>
        {showHint && <NoMenusHint environment={environmentName} ownerName={access.ownerName} />}
        <Outlet />
      </>
    );
  }

  if (access.status === "loading") return <AppLoadingSpinner />;
  if (access.status === "error") return <AccessLoadError onRetry={access.retry} />;
  const refusedName = refusedMenuName(feature, relative, access, t);
  if (refusedName) {
    return (
      <NoAccessPage
        menuName={refusedName}
        environment={environmentName}
        ownerName={access.ownerName}
        itemId={itemId}
        holdsAny={access.holdsAny}
      />
    );
  }
  return <Outlet />;
};
