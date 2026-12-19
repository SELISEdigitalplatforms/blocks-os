import { CircleCheck, Info, OctagonAlert, TriangleAlert, X } from "lucide-react";
import type { LucideIcon } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { bannerIconClasses, bannerVariantClasses } from "@/components/ui-kits/banner/banner";
import { cn } from "@/lib/utils";
import {
  PLATFORM_BANNER_VARIANTS,
  type IPlatformBanner,
  type PlatformBannerType,
} from "@/components/platform-banner/platform-banner.types";

const I18N_MODULE = "os.shared";

const TYPE_ICONS: Record<PlatformBannerType, LucideIcon> = {
  Info,
  Warning: TriangleAlert,
  Critical: OctagonAlert,
  Success: CircleCheck,
};

interface IPlatformBannerStripProps {
  banner: Pick<IPlatformBanner, "type" | "message" | "isClosable" | "details">;
  /** The banner's link (shown only with a details window). */
  onOpenDetails?: () => void;
  /** The close button (shown only when the banner is closable). */
  onClose?: () => void;
  className?: string;
}

/**
 * One banner as users see it: a full-width strip in its type's colours with the message, the details link and the
 * close button. The message and link text are the admin's own words, shown as plain text.
 */
export function PlatformBannerStrip({
  banner,
  onOpenDetails,
  onClose,
  className,
}: Readonly<IPlatformBannerStripProps>) {
  const { t } = useT(I18N_MODULE);
  const variant = PLATFORM_BANNER_VARIANTS[banner.type] ?? "info";
  const Icon = TYPE_ICONS[banner.type] ?? Info;
  const linkText = banner.details?.linkText.trim() || t("PLATFORM_BANNER.LEARN_MORE");

  return (
    <div
      data-banner-type={banner.type}
      className={cn(
        "flex w-full items-start gap-2.5 border-b px-4 py-2 text-sm",
        bannerVariantClasses[variant],
        className,
      )}
    >
      <Icon className={cn("mt-0.5 h-4 w-4 shrink-0", bannerIconClasses[variant])} aria-hidden />
      <p className="min-w-0 flex-1 wrap-anywhere">
        <span>{banner.message}</span>
        {banner.details && (
          <>
            {" "}
            <button
              type="button"
              onClick={onOpenDetails}
              className="font-semibold underline underline-offset-2"
            >
              {linkText}
            </button>
          </>
        )}
      </p>
      {banner.isClosable && (
        // A 44 × 44 px target on small screens and 36 × 36 px from `sm`; the negative margins keep the strip's height.
        <button
          type="button"
          onClick={onClose}
          aria-label={t("PLATFORM_BANNER.CLOSE_THIS_NOTICE")}
          className="-my-3 -mr-2 flex h-11 w-11 shrink-0 items-center justify-center rounded-md opacity-80 hover:opacity-100 focus-visible:outline-2 sm:-my-2 sm:h-9 sm:w-9"
        >
          <X className="h-[18px] w-[18px]" aria-hidden />
        </button>
      )}
    </div>
  );
}
