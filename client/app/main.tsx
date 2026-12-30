import "@seliseblocks/genesis-os/lib";
import "./i18n";
import "@/styles/globals.css";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { RouterProvider } from "react-router/dom";
import { NuqsAdapter } from "nuqs/adapters/react-router/v8";
import { Toaster } from "./components/ui-kits/toaster/toaster";
import { TooltipProvider } from "./components/ui-kits/tooltip/tooltip";
import QueryProvider from "./providers/query-provider";
import { SERVICE_NAME } from "@/constants/service.constant";
import { router } from "./router";
import { setBillingUpgradeNavigator } from "@/lib/billing-refusal";
import { BlocksAppLayout, ThemeProvider } from "@seliseblocks/genesis-os/providers";
import { RollbarProvider } from "@seliseblocks/genesis-os/observability";
import { captureDeepLink } from "@/lib/deep-link";
import { applyDocumentDirection, DocumentDirection } from "@/lib/document-direction";
import { getLanguageCode } from "@seliseblocks/genesis-os";
import { MergeAnnouncementBanner } from "@/components/merge-announcement/merge-announcement-banner";
import { DataTransferProvider } from "@/components/data-transfer";

// Before the router mounts: the guards redirect straight away and drop the query string.
captureDeepLink(window.location);

// Before the first render, so a stored right-to-left language applies before first paint.
applyDocumentDirection(getLanguageCode());

// Lets the toaster (rendered outside the router) open the Subscription & usage page without a page load.
setBillingUpgradeNavigator((path) => void router.navigate(path));

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <RollbarProvider service={SERVICE_NAME}>
      <QueryProvider>
        <ThemeProvider>
          <NuqsAdapter>
            <TooltipProvider>
              <BlocksAppLayout
                config={{
                  name: SERVICE_NAME,
                  appLogoUrl: {
                    dark: "/blocks-logos/os_dark_mode.svg",
                    light: "/blocks-logos/os_light_mode.svg",
                  },
                }}
              >
                <DocumentDirection />
                <DataTransferProvider />
                {/* Temporary: Blocks OS merge announcement (until 20 Dec 2026). */}
                <MergeAnnouncementBanner />
                <RouterProvider router={router} />
              </BlocksAppLayout>
              <Toaster />
            </TooltipProvider>
          </NuqsAdapter>
        </ThemeProvider>
      </QueryProvider>
    </RollbarProvider>
  </StrictMode>,
);
