import type { CSSProperties } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useViews } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

/** The side bar: the active view's title and content. */
export const SideBar = ({ style }: Readonly<{ style?: CSSProperties }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const views = useViews();
  const activeView = useWorkbenchUi((state) => state.activeView);
  const view = views.find((item) => item.id === activeView) ?? views[0];
  if (!view) return null;
  const Content = view.component;
  return (
    <aside className="wb-side" style={style} aria-label={t(view.titleKey)}>
      <div className="wb-view-title">{t(view.titleKey)}</div>
      <Content />
    </aside>
  );
};
