import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { LimitsPlanView } from "@/modules/logic/function-app/components/limits/limits-plan-view";
import { useFreshProjectLimits } from "@/modules/logic/function-app/hooks/use-project-limits";

/**
 * Project page "Limits & plan": every value that applies to this project, read-only (no edit controls; the Blocks
 * admin changes them). Read again each time the page opens.
 */
export const LimitsPlanSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data, isLoading, isError, refetch } = useFreshProjectLimits();

  const body = () => {
    if (data) return <LimitsPlanView limits={data} />;
    if (isLoading) return <p className="se-hint">{t("LIMITS.LOADING")}</p>;
    if (isError)
      return (
        <div className="se-row">
          <span className="se-err" role="alert">
            {t("LIMITS.LOAD_FAILED")}
          </span>
          <button type="button" className="se-btn" onClick={() => refetch()}>
            <span>{t("OS_PAGES.TRY_AGAIN")}</span>
          </button>
        </div>
      );
    return null;
  };

  return (
    <div className="se-section">
      <h2 className="se-title">{t("LIMITS.TITLE")}</h2>
      {data && <p className="se-label">{t("LIMITS.PLAN", { plan: t(data.plan === "free" ? "LIMITS.PLAN_FREE" : "LIMITS.PLAN_SUBSCRIBED") })}</p>}
      <p className="se-subtitle">{t("LIMITS.SUBTITLE")}</p>
      {body()}
    </div>
  );
};
