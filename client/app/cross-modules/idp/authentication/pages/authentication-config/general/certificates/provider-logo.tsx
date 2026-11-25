import { useState } from "react";
import { cn } from "@/lib/utils";
import type { ExternalIdp } from "@blocks-idp/authentication/constants/authentication.constant";
import { DEFAULT_PROVIDER_CONFIG } from "@blocks-idp/authentication/components/identity-provider/identity-provider-visual.constant";

type ProviderLogoProps = {
  /** The catalogue type; `undefined` (a name outside the catalogue) shows the fallback icon. */
  provider: ExternalIdp | undefined;
  /** `tile`: the 40 px gallery card tile. `inline`: 20 px, beside a name or in the dropdown. */
  size: "tile" | "inline";
};

/**
 * An external IdP's logo, used unchanged. Black marks (`lightTile`) sit on a white backing that
 * stays white in dark mode, where `bg-background` would put them on near-black. Every place that
 * shows a logo also shows the provider's name, so the image is decorative (`alt=""`).
 *
 * A type without a logo, or a logo that fails to load, gets the shared default icon on `bg-muted`
 * instead, never the white backing and never a broken image.
 */
export function ProviderLogo({ provider, size }: Readonly<ProviderLogoProps>) {
  const src = provider?.imageSrc ?? "";
  // Keyed by source, so a reused instance that is handed another logo tries that one afresh.
  const [failedSrc, setFailedSrc] = useState<string | null>(null);

  if (!src || failedSrc === src) {
    const { Icon, iconBg, iconColor } = DEFAULT_PROVIDER_CONFIG;
    return size === "tile" ? (
      <div
        aria-hidden="true"
        className={cn("flex h-10 w-10 shrink-0 items-center justify-center rounded-[10px]", iconBg)}
      >
        <Icon className={cn("h-[18px] w-[18px]", iconColor)} />
      </div>
    ) : (
      <span
        aria-hidden="true"
        className={cn("inline-flex h-5 w-5 shrink-0 items-center justify-center rounded", iconBg)}
      >
        <Icon className={cn("h-3.5 w-3.5", iconColor)} />
      </span>
    );
  }

  const onError = () => setFailedSrc(src);

  if (size === "tile") {
    return (
      <div
        className={cn(
          "flex h-10 w-10 shrink-0 items-center justify-center rounded-[10px] border",
          provider?.lightTile ? "bg-white" : "bg-background",
        )}
      >
        <img src={src} alt="" className="h-5 w-5 object-contain" onError={onError} />
      </div>
    );
  }

  if (provider?.lightTile) {
    return (
      <span
        aria-hidden="true"
        className="inline-flex h-5 w-5 shrink-0 items-center justify-center rounded bg-white"
      >
        <img src={src} alt="" className="h-5 w-5 object-contain" onError={onError} />
      </span>
    );
  }

  return <img src={src} alt="" className="h-5 w-5 shrink-0 object-contain" onError={onError} />;
}
