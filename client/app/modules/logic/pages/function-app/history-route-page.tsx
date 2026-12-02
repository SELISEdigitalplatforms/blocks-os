import { HistoryPage } from "@/modules/logic/function-app/pages/history-page/history-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function HistoryRoutePage() {
  return (
    <PodsOnly>
      <HistoryPage />
    </PodsOnly>
  );
}
