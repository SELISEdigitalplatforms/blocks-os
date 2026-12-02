import { DeploysPage } from "@/modules/logic/function-app/pages/deploys-page/deploys-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function DeploysRoutePage() {
  return (
    <PodsOnly>
      <DeploysPage />
    </PodsOnly>
  );
}
