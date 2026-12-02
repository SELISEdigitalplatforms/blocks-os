import { PackagesPage } from "@/modules/logic/function-app/pages/packages-page/packages-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function PackagesRoutePage() {
  return (
    <PodsOnly>
      <PackagesPage />
    </PodsOnly>
  );
}
