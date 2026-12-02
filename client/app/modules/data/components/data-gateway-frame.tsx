import "@/pages/console/console.css";
import "@/layouts/project-overview/project.css";
import "@/styles/frost-pages.css";
import type { ReactNode } from "react";
import { cn } from "@/lib/utils";
import { RoutePageHeader } from "@/components/route-page-header/route-page-header";

/**
 * The frame every data-gateway and storage page renders in: the Blocks One frosted look shared with secret
 * management and IAM (dotted paper behind, kit cards and tables turned to glass by the
 * `os-frost-pages` scope), and the same page padding. `fill` lets a page that manages its own
 * scrolling (the schema explorer, security, the playground) take the full height on large screens.
 */
export function DataGatewayFrame({
  children,
  fill = false,
  header = true,
  title,
  titleSuffix,
  className,
}: Readonly<{
  /** Beside the title: the data gateway's endpoint chip. */
  titleSuffix?: ReactNode;
  /** Overrides the sidebar entry's name, for a page under an entry (Search, Trash). */
  title?: string;
  children: ReactNode;
  fill?: boolean;
  /** The route's title and description from its sidebar entry, as on secret management. */
  header?: boolean;
  className?: string;
}>) {
  return (
    <main
      className={cn(
        "os-console os-frost-pages frost-backdrop frost-scope flex min-h-full flex-col gap-6 px-5 pb-8 pt-5 sm:px-8 lg:pb-10 lg:pt-6",
        fill && "lg:h-full",
        className,
      )}
    >
      {header && (
        <RoutePageHeader title={title} titleSuffix={titleSuffix} className="mb-0 sm:mb-0" />
      )}
      {children}
    </main>
  );
}
