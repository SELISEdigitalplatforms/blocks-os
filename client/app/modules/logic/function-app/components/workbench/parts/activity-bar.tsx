import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useViews } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

/**
 * The activity bar: one icon per registered view. Clicking the open view's icon again hides the side bar (VS Code),
 * clicking another shows that view.
 */
export const ActivityBar = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const views = useViews();
  const { activeView, setActiveView } = useWorkbenchUi();
  const sideCollapsed = useWorkbenchPrefs((state) => state.prefs.sideCollapsed);
  const update = useWorkbenchPrefs((state) => state.update);

  const select = (id: string) => {
    if (id === activeView && !sideCollapsed) {
      update({ sideCollapsed: true });
      return;
    }
    setActiveView(id);
    update({ sideCollapsed: false });
  };

  return (
    <nav className="wb-act" aria-label={t("WORKBENCH.ACTIVITY_BAR")}>
      {views.map((view) => {
        const Icon = view.icon;
        const Badge = view.badge;
        return (
          <button
            key={view.id}
            type="button"
            className="wb-act-item"
            title={t(view.titleKey)}
            aria-label={t(view.titleKey)}
            aria-pressed={view.id === activeView && !sideCollapsed}
            onClick={() => select(view.id)}
          >
            <Icon className="h-6 w-6" strokeWidth={1.5} />
            {Badge && <Badge />}
          </button>
        );
      })}
    </nav>
  );
};
