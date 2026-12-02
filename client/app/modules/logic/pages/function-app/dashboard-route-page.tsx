import { DashboardPage } from "@/modules/logic/function-app/pages/dashboard-page/dashboard-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function DashboardRoutePage() {
  return (
    <PodsOnly>
      <DashboardPage />
    </PodsOnly>
  );
}
