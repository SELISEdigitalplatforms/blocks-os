import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import {
  DialogClose,
  DialogContent,
  DialogFooter,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { PlatformBannerMarkdown } from "@/components/platform-banner/platform-banner-markdown";
import type { IPlatformBannerDetails } from "@/components/platform-banner/platform-banner.types";
import { cn } from "@/lib/utils";

const I18N_MODULE = "os.shared";

interface IPlatformBannerDetailsProps {
  details: Pick<IPlatformBannerDetails, "title" | "content">;
  /**
   * Inline: rendered in place (the editor's preview card), without the dialog around it. Otherwise this is the
   * content of a ui-kit `Dialog` the caller opens, and Close closes that dialog.
   */
  inline?: boolean;
  /** Shown instead of an empty title (the editor's placeholder). */
  titlePlaceholder?: string;
  className?: string;
}

/** A banner's details window: its title, the formatted content and a Close button. */
export function PlatformBannerDetails({
  details,
  inline = false,
  titlePlaceholder,
  className,
}: Readonly<IPlatformBannerDetailsProps>) {
  const { t } = useT(I18N_MODULE);
  const title = details.title.trim();
  const titleText = title || titlePlaceholder;
  const titleClass = cn(
    "pr-6 text-lg font-semibold leading-7 text-high-emphasis",
    !title && "italic text-muted-foreground",
  );

  if (inline) {
    return (
      <div className={cn("rounded-lg bg-background p-5 shadow-lg", className)}>
        <h3 className={titleClass}>{titleText}</h3>
        <PlatformBannerMarkdown content={details.content} className="mt-3" />
        <div className="mt-4 flex justify-end">
          {/* The preview only shows the button; it has nothing to close. */}
          <Button variant="outline" size="sm" tabIndex={-1} aria-hidden>
            {t("PLATFORM_BANNER.CLOSE")}
          </Button>
        </div>
      </div>
    );
  }

  return (
    <DialogContent
      aria-describedby={undefined}
      className={cn("max-h-[calc(100dvh-2rem)] max-w-[560px] overflow-y-auto", className)}
    >
      <DialogTitle className={titleClass}>{titleText}</DialogTitle>
      <PlatformBannerMarkdown content={details.content} />
      <DialogFooter>
        <DialogClose asChild>
          <Button variant="outline">{t("PLATFORM_BANNER.CLOSE")}</Button>
        </DialogClose>
      </DialogFooter>
    </DialogContent>
  );
}
