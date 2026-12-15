import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { PlatformBannerDetails } from "@/components/platform-banner/platform-banner-details";
import type { IPlatformBannerDetails } from "@/components/platform-banner/platform-banner.types";

interface IPlatformBannerDialogProps {
  details: Pick<IPlatformBannerDetails, "title" | "content">;
  onClose: () => void;
}

/**
 * A banner's details window for users. Loaded lazily by the banner stack, so the window and its Markdown view stay
 * out of the console's first load. Esc, the overlay and Close all close it; the ui-kit `Dialog` traps focus and
 * returns it to the link that opened it.
 */
export default function PlatformBannerDialog({
  details,
  onClose,
}: Readonly<IPlatformBannerDialogProps>) {
  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open) onClose();
      }}
    >
      <PlatformBannerDetails details={details} className="w-[calc(100%-2rem)]" />
    </Dialog>
  );
}
