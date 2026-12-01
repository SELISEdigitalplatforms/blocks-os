import { Link } from "react-router";
import { Logo } from "@seliseblocks/genesis-os/components";
import { useLogo } from "@seliseblocks/genesis-os/hooks";

/**
 * The sidebar wordmark, linking back to the console.
 *
 * Uses the configured light/dark Blocks OS wordmark, preserving per-tenant branding.
 */
export function SidebarBrand() {
  const { appLightLogo, appDarkLogo } = useLogo();

  return (
    <Link
      to="/app/console"
      aria-label="Go to Console"
      className="flex items-center gap-3 px-3 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
    >
      <Logo
        lightSrc={appLightLogo}
        darkSrc={appDarkLogo}
        alt="Blocks OS"
        className="h-auto w-[72px]"
      />
    </Link>
  );
}
