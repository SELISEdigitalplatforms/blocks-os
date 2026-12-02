"use client";

import { DataGatewaySections } from "@/modules/data/data-gateway/components/page-bar/data-gateway-sections";
import { DataGatewayUtilities } from "@/modules/data/data-gateway/components/page-bar/data-gateway-utilities";
import { PublishControl } from "@/modules/data/data-gateway/components/page-bar/publish-control";

/**
 * One bar for every Data Gateway section.
 *
 * Each page used to build its own header out of a breadcrumb and a copy of
 * `DataGatewayActions`, which meant the same destinations were presented five
 * slightly different ways and Publish only existed on one of them. This is that
 * header, once: identity, sections and state all on the one row.
 */
export const DataGatewayPageBar = () => {
  return (
    <div className="flex min-w-0 shrink-0 flex-wrap items-center gap-x-3 border-b border-border/50 lg:h-[52px] lg:flex-nowrap lg:items-stretch">
      {/* The page header names the page and carries the endpoint; the tabs start at the left. */}
      <DataGatewaySections />

      <div className="hidden flex-1 lg:block" />

      <div className="order-2 flex shrink-0 items-center gap-2 lg:order-0">
        <DataGatewayUtilities />
        <PublishControl />
      </div>
    </div>
  );
};
