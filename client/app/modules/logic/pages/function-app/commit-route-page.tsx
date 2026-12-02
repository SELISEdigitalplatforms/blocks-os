import { CommitPage } from "@/modules/logic/function-app/pages/commit-page/commit-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function CommitRoutePage() {
  return (
    <PodsOnly>
      <CommitPage />
    </PodsOnly>
  );
}
