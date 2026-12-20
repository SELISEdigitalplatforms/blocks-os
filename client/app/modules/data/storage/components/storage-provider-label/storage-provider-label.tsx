import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import {
  getStorageProvider,
  type StorageProviderIcon,
} from "@/modules/data/storage/utils/storage-provider";
import { HardDrive, PackageOpen } from "lucide-react";

type StorageProviderLabelSize = "sm" | "md";

type StorageProviderLabelProps = {
  /** The stored `storageStrategy`. */
  value: string | null | undefined;
  /** `sm`: the card's provider line (20 px tile). `md`: the details drawer (32 px tile). */
  size?: StorageProviderLabelSize;
  className?: string;
  labelClassName?: string;
};

const TILE_CLASSES: Record<StorageProviderLabelSize, string> = {
  sm: "h-5 w-5",
  md: "h-8 w-8",
};

const ICON_CLASSES: Record<StorageProviderLabelSize, string> = {
  sm: "h-3.5 w-3.5",
  md: "h-4 w-4",
};

const ICON_PIXELS: Record<StorageProviderLabelSize, number> = { sm: 14, md: 16 };

const IMAGE_SOURCES: Partial<Record<StorageProviderIcon, string>> = {
  amazon: "/assets/images/amazon.png",
  azure: "/assets/images/azure.png",
};

/**
 * The provider tile and label of a storage configuration. The label is the accessible text, so the
 * icon is decorative. For "Other" the stored value shows in a tooltip on hover and keyboard focus.
 */
export function StorageProviderLabel({
  value,
  size = "sm",
  className,
  labelClassName,
}: Readonly<StorageProviderLabelProps>) {
  const provider = getStorageProvider(value);
  const iconClass = ICON_CLASSES[size];
  const imageSource = IMAGE_SOURCES[provider.icon];

  let icon: React.ReactNode;
  if (imageSource) {
    icon = (
      <img
        src={imageSource}
        alt=""
        width={ICON_PIXELS[size]}
        height={ICON_PIXELS[size]}
        className={cn(iconClass, "object-contain")}
      />
    );
  } else if (provider.icon === "sftp") {
    icon = <PackageOpen className={iconClass} aria-hidden="true" />;
  } else {
    icon = <HardDrive className={iconClass} aria-hidden="true" />;
  }

  const label =
    provider.isOther && provider.rawValue ? (
      <Tooltip>
        <TooltipTrigger asChild>
          {/* A span, not a button: the card keeps its menu trigger as its only button. It is
              focusable so keyboard users can open the tooltip, which Radix links to it with
              aria-describedby. */}
          <span
            tabIndex={0} // NOSONAR: focusable on purpose (spec T6); a button would add a second card button
            className={cn(
              "rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-ring",
              labelClassName,
            )}
          >
            {provider.label}
          </span>
        </TooltipTrigger>
        <TooltipContent>{provider.rawValue}</TooltipContent>
      </Tooltip>
    ) : (
      <span className={labelClassName}>{provider.label}</span>
    );

  return (
    <div className={cn("flex items-center", className)} data-provider={provider.key}>
      <div
        className={cn(
          "flex shrink-0 items-center justify-center rounded",
          TILE_CLASSES[size],
          provider.colorClass,
        )}
        aria-hidden="true"
      >
        {icon}
      </div>
      {label}
    </div>
  );
}
