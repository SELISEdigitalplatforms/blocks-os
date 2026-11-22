import { DataGatewayContents } from "@/cross-modules/data-gateway/pages/data-gateway/data-gateway-contents"
import { DataGatewayPageBar } from "@/modules/data/data-gateway/components/page-bar"

/**
 * The Data Gateway's data source, collection naming and analytics settings, in the Data Gateway
 * itself (the gateway's Configure opens it). The old secret-management/data-gateway page redirects here.
 */
const DataGatewayConfigurationPage = () => {
  return (
    <main className="flex flex-col gap-4 p-6">
      <DataGatewayPageBar />
      <DataGatewayContents />
    </main>
  )
}

export default DataGatewayConfigurationPage
