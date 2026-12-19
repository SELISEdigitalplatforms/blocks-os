import { useMemo, useState } from "react";
import { Link } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import type { TFunction } from "@seliseblocks/genesis-os/i18n";
import { ArrowDown, ArrowUp, Megaphone, Pencil, Plus, Trash2 } from "lucide-react";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { PageHeader } from "@/components/page-header/page-header";
import { PLATFORM_BANNER_APPS } from "@/components/platform-banner/platform-banner-apps";
import { PLATFORM_BANNER_VARIANTS } from "@/components/platform-banner/platform-banner.types";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Banner, bannerVariantClasses } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Switch } from "@/components/ui-kits/switch/switch";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { formatUiNumber } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import {
  BANNER_LIMITS,
  BANNER_STATUSES,
  STATUS_BADGES,
  STATUS_LABELS,
  TYPE_LABELS,
  formatBannerDate,
  httpStatusOf,
} from "@/pages/platform-admin/banners/banner-status";
import {
  useDeletePlatformBanner,
  usePlatformBanners,
  useReorderPlatformBanners,
  useTogglePlatformBanner,
} from "@/pages/platform-admin/banners/use-platform-banners";
import type {
  IPlatformBannerListItem,
  PlatformBannerStatus,
} from "@/pages/platform-admin/platform-admin.service";

const I18N_MODULE = "os.platform-admin";

type StatusFilter = "All" | PlatformBannerStatus;

const FILTER_LABELS: Record<StatusFilter, string> = {
  All: "PLATFORM_ADMIN.BANNER_FILTER_ALL",
  Live: "PLATFORM_ADMIN.BANNER_FILTER_LIVE",
  Scheduled: "PLATFORM_ADMIN.BANNER_STATUS_SCHEDULED",
  Ended: "PLATFORM_ADMIN.BANNER_STATUS_ENDED",
  Off: "PLATFORM_ADMIN.BANNER_STATUS_OFF",
};

const targets = (banner: IPlatformBannerListItem, appId: string) =>
  banner.allApps || banner.apps.includes(appId);

/** "None", "1 banner", "{count} banners" or, past the 3 an app shows, "3 of {count} shown". */
function ShowingNowValue({ count, t }: Readonly<{ count: number; t: TFunction }>) {
  if (count === 0) {
    return <span className="text-muted-foreground">{t("PLATFORM_ADMIN.BANNER_SHOWING_NONE")}</span>;
  }
  if (count > BANNER_LIMITS.shownPerApp) {
    return (
      <span className="text-warning-700">
        {t("PLATFORM_ADMIN.BANNER_SHOWING_LIMITED", {
          shown: formatUiNumber(BANNER_LIMITS.shownPerApp),
          count: formatUiNumber(count),
        })}
      </span>
    );
  }
  return (
    <span>
      {count === 1
        ? t("PLATFORM_ADMIN.BANNER_SHOWING_ONE")
        : t("PLATFORM_ADMIN.BANNER_SHOWING_COUNT", { count: formatUiNumber(count) })}
    </span>
  );
}

function ShowingNow({
  banners,
  t,
}: Readonly<{ banners: IPlatformBannerListItem[]; t: TFunction }>) {
  const live = banners.filter((banner) => banner.status === "Live");
  return (
    <Card>
      <CardContent className="p-4">
        <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
          <h2 className="text-sm font-semibold">{t("PLATFORM_ADMIN.BANNER_SHOWING_NOW")}</h2>
          <p className="text-xs text-muted-foreground">
            {t("PLATFORM_ADMIN.BANNER_SHOWING_NOW_HINT")}
          </p>
        </div>
        <ul className="mt-3 flex flex-wrap gap-2.5">
          {PLATFORM_BANNER_APPS.map((app) => (
            <li
              key={app.id}
              className="flex-[1_1_8.75rem] rounded-md border bg-muted/40 px-3 py-2.5"
            >
              <p className="text-sm">{t(app.labelKey)}</p>
              <p className="mt-0.5 text-sm font-medium">
                <ShowingNowValue
                  count={live.filter((banner) => targets(banner, app.id)).length}
                  t={t}
                />
              </p>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}

interface IBannerRowProps {
  banner: IPlatformBannerListItem;
  /** Position in the full list (0 is the top); the arrows always move within the full list. */
  index: number;
  total: number;
  busy: boolean;
  t: TFunction;
  onMove: (index: number, direction: -1 | 1) => void;
  onToggle: (banner: IPlatformBannerListItem) => void;
  onDelete: (banner: IPlatformBannerListItem) => void;
}

function BannerRow({
  banner,
  index,
  total,
  busy,
  t,
  onMove,
  onToggle,
  onDelete,
}: Readonly<IBannerRowProps>) {
  const status = STATUS_BADGES[banner.status];
  const variant = PLATFORM_BANNER_VARIANTS[banner.type];
  const name = banner.name;
  return (
    <TableRow data-banner-id={banner.id}>
      <TableCell className="align-top">
        <div className="flex items-center gap-1.5">
          <span className="min-w-5 text-right font-semibold text-high-emphasis">
            {formatUiNumber(index + 1)}
          </span>
          <div className="flex flex-col gap-0.5">
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="h-7 w-8"
              aria-label={t("PLATFORM_ADMIN.BANNER_MOVE_UP", { name })}
              disabled={busy || index === 0}
              onClick={() => onMove(index, -1)}
            >
              <ArrowUp className="h-4 w-4" aria-hidden />
            </Button>
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="h-7 w-8"
              aria-label={t("PLATFORM_ADMIN.BANNER_MOVE_DOWN", { name })}
              disabled={busy || index === total - 1}
              onClick={() => onMove(index, 1)}
            >
              <ArrowDown className="h-4 w-4" aria-hidden />
            </Button>
          </div>
        </div>
      </TableCell>
      <TableCell className="min-w-56 align-top whitespace-normal">
        <p className="font-medium text-high-emphasis">{name}</p>
        <p className="mt-0.5 wrap-break-word text-muted-foreground">{banner.message}</p>
        {banner.hasDetails && (
          <Badge variant="outline" className="mt-1.5 w-fit text-xs">
            {t("PLATFORM_ADMIN.BANNER_WITH_DETAILS_WINDOW")}
          </Badge>
        )}
      </TableCell>
      <TableCell className="align-top">
        <Badge variant="outline" className={cn("w-fit", bannerVariantClasses[variant])}>
          {t(TYPE_LABELS[banner.type])}
        </Badge>
      </TableCell>
      <TableCell className="align-top">
        <div className="flex flex-wrap gap-1">
          {banner.allApps ? (
            <Badge variant="outline" className="text-xs">
              {t("PLATFORM_ADMIN.BANNER_ALL_APPS")}
            </Badge>
          ) : (
            PLATFORM_BANNER_APPS.filter((app) => banner.apps.includes(app.id)).map((app) => (
              <Badge key={app.id} variant="outline" className="text-xs">
                {t(app.labelKey)}
              </Badge>
            ))
          )}
        </div>
      </TableCell>
      <TableCell className="align-top">
        <p className="text-high-emphasis">
          {banner.startsAt
            ? formatBannerDate(banner.startsAt)
            : t("PLATFORM_ADMIN.BANNER_AS_SOON_AS_IT_IS_ON")}
        </p>
        <p className="mt-0.5 text-muted-foreground">
          {banner.endsAt
            ? t("PLATFORM_ADMIN.BANNER_TO_DATE", { date: formatBannerDate(banner.endsAt) })
            : t("PLATFORM_ADMIN.BANNER_NO_END_DATE")}
        </p>
      </TableCell>
      <TableCell className="align-top">
        <Badge variant={status.variant} className={cn("w-fit", status.className)}>
          {t(STATUS_LABELS[banner.status])}
        </Badge>
      </TableCell>
      <TableCell className="align-top">
        <div className="flex items-center justify-end gap-1">
          <Switch
            className="mr-1"
            checked={banner.isEnabled}
            disabled={busy}
            onCheckedChange={() => onToggle(banner)}
            aria-label={t("PLATFORM_ADMIN.BANNER_SHOW_NAMED_TO_USERS", { name })}
          />
          <Button
            asChild
            variant="ghost"
            size="icon"
            aria-label={t("PLATFORM_ADMIN.BANNER_EDIT_NAMED", { name })}
          >
            <Link to={banner.id}>
              <Pencil className="h-4 w-4" aria-hidden />
            </Link>
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="icon"
            className="text-destructive"
            aria-label={t("PLATFORM_ADMIN.BANNER_DELETE_NAMED", { name })}
            disabled={busy}
            onClick={() => onDelete(banner)}
          >
            <Trash2 className="h-4 w-4" aria-hidden />
          </Button>
        </div>
      </TableCell>
    </TableRow>
  );
}

/** The toast or reload message for a failed list action: 409 and 404 mean the list moved on and is reloaded. */
const failureMessage = (error: unknown, fallbackKey: string, conflictKey: string, t: TFunction) => {
  const status = httpStatusOf(error);
  if (status === 409) return t(conflictKey);
  if (status === 404) return t("PLATFORM_ADMIN.BANNER_GONE_RELOADED");
  return t(fallbackKey);
};

/** Platform Admin › Banners: every banner in list order, with its status, order and actions. */
export function PlatformBannersPage() {
  const { t } = useT(I18N_MODULE);
  const [filter, setFilter] = useState<StatusFilter>("All");
  const [deleteTarget, setDeleteTarget] = useState<IPlatformBannerListItem | null>(null);

  const { data, isLoading, isError, refetch } = usePlatformBanners();
  const reorder = useReorderPlatformBanners();
  const toggle = useTogglePlatformBanner();
  const remove = useDeletePlatformBanner();

  const banners = useMemo(() => data?.banners ?? [], [data?.banners]);
  const counts = useMemo(() => {
    const result: Record<StatusFilter, number> = {
      All: banners.length,
      Live: 0,
      Scheduled: 0,
      Ended: 0,
      Off: 0,
    };
    banners.forEach((banner) => (result[banner.status] += 1));
    return result;
  }, [banners]);
  const busy = reorder.isPending || toggle.isPending || remove.isPending;

  const onMove = async (index: number, direction: -1 | 1) => {
    const ids = banners.map((banner) => banner.id);
    const target = index + direction;
    if (target < 0 || target >= ids.length) return;
    [ids[index], ids[target]] = [ids[target], ids[index]];
    try {
      await reorder.mutateAsync(ids);
      showSuccessToast({ description: t("PLATFORM_ADMIN.BANNER_ORDER_SAVED") });
    } catch (error) {
      showErrorToast({
        errors: failureMessage(
          error,
          "PLATFORM_ADMIN.BANNER_COULD_NOT_SAVE_ORDER",
          "PLATFORM_ADMIN.BANNER_LIST_CHANGED_RELOADED",
          t,
        ),
      });
    }
  };

  const onToggle = async (banner: IPlatformBannerListItem) => {
    try {
      const result = await toggle.mutateAsync(banner);
      const name = result.banner.name;
      showSuccessToast({
        description: result.banner.isEnabled
          ? t("PLATFORM_ADMIN.BANNER_TURNED_ON", { name })
          : t("PLATFORM_ADMIN.BANNER_TURNED_OFF", { name }),
      });
    } catch (error) {
      showErrorToast({
        errors: failureMessage(
          error,
          "PLATFORM_ADMIN.BANNER_COULD_NOT_CHANGE",
          "PLATFORM_ADMIN.BANNER_CHANGED_RELOADED",
          t,
        ),
      });
    }
  };

  const onConfirmDelete = async () => {
    if (!deleteTarget) return;
    try {
      await remove.mutateAsync(deleteTarget.id);
      showSuccessToast({ description: t("PLATFORM_ADMIN.BANNER_DELETED") });
    } catch (error) {
      showErrorToast({
        errors: failureMessage(
          error,
          "PLATFORM_ADMIN.BANNER_COULD_NOT_DELETE",
          "PLATFORM_ADMIN.BANNER_CHANGED_RELOADED",
          t,
        ),
      });
    }
    setDeleteTarget(null);
  };

  const rows = banners
    .map((banner, index) => ({ banner, index }))
    .filter(({ banner }) => filter === "All" || banner.status === filter);

  const renderTable = () => {
    if (isLoading) {
      return (
        <div className="space-y-3 p-4" data-testid="platform-banners-loading">
          {["skeleton-1", "skeleton-2", "skeleton-3", "skeleton-4"].map((key) => (
            <Skeleton key={key} className="h-12 w-full" />
          ))}
        </div>
      );
    }
    if (isError) {
      return (
        <div className="p-4">
          <Banner
            variant="destructive"
            className="mb-0"
            title={t("PLATFORM_ADMIN.BANNER_COULD_NOT_LOAD")}
          >
            <Button
              type="button"
              variant="link"
              className="h-auto p-0"
              onClick={() => void refetch()}
            >
              {t("PLATFORM_ADMIN.BANNER_TRY_AGAIN")}
            </Button>
          </Banner>
        </div>
      );
    }
    if (rows.length === 0) {
      return (
        <EmptyState
          icon={Megaphone}
          className="border-0 shadow-none"
          title={t("PLATFORM_ADMIN.BANNER_NONE_HERE")}
          description=""
        />
      );
    }
    return (
      <Table className="min-w-[56rem]">
        <TableHeader>
          <TableRow>
            <TableHead>{t("PLATFORM_ADMIN.BANNER_COLUMN_ORDER")}</TableHead>
            <TableHead>{t("PLATFORM_ADMIN.BANNER_COLUMN_BANNER")}</TableHead>
            <TableHead>{t("PLATFORM_ADMIN.BANNER_COLUMN_TYPE")}</TableHead>
            <TableHead>{t("PLATFORM_ADMIN.BANNER_COLUMN_APPS")}</TableHead>
            <TableHead>{t("PLATFORM_ADMIN.BANNER_COLUMN_WHEN")}</TableHead>
            <TableHead>{t("PLATFORM_ADMIN.STATUS")}</TableHead>
            <TableHead className="text-right">{t("PLATFORM_ADMIN.ACTIONS")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map(({ banner, index }) => (
            <BannerRow
              key={banner.id}
              banner={banner}
              index={index}
              total={banners.length}
              busy={busy}
              t={t}
              onMove={(i, direction) => void onMove(i, direction)}
              onToggle={(target) => void onToggle(target)}
              onDelete={setDeleteTarget}
            />
          ))}
        </TableBody>
      </Table>
    );
  };

  return (
    <main className="p-4 md:p-6">
      <PageHeader
        title={t("PLATFORM_ADMIN.BANNERS")}
        description={t("PLATFORM_ADMIN.BANNERS_DESCRIPTION")}
        actions={
          <Button asChild>
            <Link to="new">
              <Plus className="h-4 w-4" aria-hidden />
              {t("PLATFORM_ADMIN.NEW_BANNER")}
            </Link>
          </Button>
        }
      />
      <ShowingNow banners={banners} t={t} />
      <fieldset className="mt-5">
        <legend className="sr-only">{t("PLATFORM_ADMIN.BANNER_FILTER_BANNERS")}</legend>
        <div className="flex flex-wrap gap-1.5">
          {(["All", ...BANNER_STATUSES] as StatusFilter[]).map((key) => (
            <Button
              key={key}
              type="button"
              variant="outline"
              size="sm"
              aria-pressed={filter === key}
              className={cn(filter === key && "border-primary bg-primary/10 text-primary")}
              onClick={() => setFilter(key)}
            >
              {t("PLATFORM_ADMIN.BANNER_FILTER_WITH_COUNT", {
                label: t(FILTER_LABELS[key]),
                count: formatUiNumber(counts[key]),
              })}
            </Button>
          ))}
        </div>
      </fieldset>
      <Card className="mt-3 overflow-x-auto">{renderTable()}</Card>
      <ConfirmDialog
        open={deleteTarget !== null}
        onOpenChange={(open) => {
          if (!open) setDeleteTarget(null);
        }}
        title={t("PLATFORM_ADMIN.BANNER_DELETE_TITLE")}
        description={t("PLATFORM_ADMIN.BANNER_DELETE_BODY", { name: deleteTarget?.name ?? "" })}
        confirmLabel={t("PLATFORM_ADMIN.BANNER_DELETE")}
        cancelLabel={t("PLATFORM_ADMIN.BANNER_CANCEL")}
        onConfirm={() => void onConfirmDelete()}
        isPending={remove.isPending}
        destructive
      />
    </main>
  );
}
