import { MergePage } from "@/modules/logic/function-app/pages/merge-page/merge-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function MergeRoutePage() {
  return (
    <PodsOnly>
      <MergePage />
    </PodsOnly>
  );
}
