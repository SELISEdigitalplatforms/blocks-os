import { PlaygroundPage } from "@/modules/logic/function-app/pages/playground-page/playground-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function PlaygroundRoutePage() {
  return (
    <PodsOnly>
      <PlaygroundPage />
    </PodsOnly>
  );
}
