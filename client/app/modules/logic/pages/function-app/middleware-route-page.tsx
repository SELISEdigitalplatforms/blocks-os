import { MiddlewarePage } from "@/modules/logic/function-app/pages/middleware-page/middleware-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function MiddlewareRoutePage() {
  return (
    <PodsOnly>
      <MiddlewarePage />
    </PodsOnly>
  );
}
