"use client";

import { DataGatewayPageBar } from "@/modules/data/data-gateway/components/page-bar";
import { PlaygroundPage } from "@/modules/data/data-gateway/components/playground/playground-page";

export const GraphQLPlayground = () => {
  return (
    <div className="flex min-h-[80dvh] w-full flex-1 flex-col gap-4 md:h-full md:min-h-0">
      <DataGatewayPageBar />
      <div className="w-full flex-1 overflow-hidden">
        <PlaygroundPage />
      </div>
    </div>
  );
};
