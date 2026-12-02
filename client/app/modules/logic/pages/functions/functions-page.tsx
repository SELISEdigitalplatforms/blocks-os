import { FunctionsPage } from "@/modules/logic/functions/pages/functions-page";
import { AppFunctionsPage } from "@/modules/logic/function-app/pages/app-functions-page/app-functions-page";
import { RuntimeSwitch } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

/** Tenants on runtime `pods` get the Function App list; every other tenant keeps the old page. */
export default function FunctionsRoutePage() {
  return <RuntimeSwitch old={<FunctionsPage />} pods={<AppFunctionsPage />} />;
}
