import { DeployDetailPage } from "@/modules/logic/function-app/pages/deploy-detail-page/deploy-detail-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function DeployDetailRoutePage() {
  return (
    <PodsOnly>
      <DeployDetailPage />
    </PodsOnly>
  );
}
