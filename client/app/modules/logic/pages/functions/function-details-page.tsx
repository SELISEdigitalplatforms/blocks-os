import { FunctionDetailPage } from "@/modules/logic/functions/pages/function-detail-page";
import { AppFunctionDetailPage } from "@/modules/logic/function-app/pages/app-function-detail-page/app-function-detail-page";
import { RuntimeSwitch } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

/** Tenants on runtime `pods` get the Function App detail page; every other tenant keeps the old page. */
export default function FunctionDetailsRoutePage() {
  return <RuntimeSwitch old={<FunctionDetailPage />} pods={<AppFunctionDetailPage />} />;
}
