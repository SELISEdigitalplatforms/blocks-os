import "@/modules/logic/function-app/components/settings-editor/settings-editor.css";
import { LimitsPlanSection } from "@/modules/logic/function-app/components/settings-editor/sections/limits-plan-section";

/** Guide page "Limits": the same read-only list as Settings › Limits & plan, from the same service answer. */
export const GuideLimitsEditor = () => (
  <div className="se">
    <div className="se-content">
      <LimitsPlanSection />
    </div>
  </div>
);
