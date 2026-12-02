import { MiddlewareListPage } from "@/modules/logic/function-app/pages/middleware-list-page/middleware-list-page";
import { PodsOnly } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

export default function MiddlewareListRoutePage() {
  return (
    <PodsOnly>
      <MiddlewareListPage />
    </PodsOnly>
  );
}
