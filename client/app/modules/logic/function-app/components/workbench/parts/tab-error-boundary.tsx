import { Component, type ErrorInfo, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

const TabFailed = ({ onRetry }: Readonly<{ onRetry: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="wb-editor-empty" role="alert">
      <p>{t("WORKBENCH.TAB_FAILED")}</p>
      <button type="button" className="wbx-btn" onClick={onRetry}>
        {t("WORKBENCH.TAB_TRY_AGAIN")}
      </button>
    </div>
  );
};

interface ITabErrorBoundaryState {
  failed: boolean;
}

/** Keeps one broken editor tab from taking down the whole workbench: it shows a short message with Try again instead. */
export class TabErrorBoundary extends Component<Readonly<{ children: ReactNode }>, ITabErrorBoundaryState> {
  state: ITabErrorBoundaryState = { failed: false };

  static getDerivedStateFromError(): ITabErrorBoundaryState {
    return { failed: true };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error("Editor tab failed to render", error, info.componentStack);
  }

  private readonly retry = () => this.setState({ failed: false });

  render() {
    return this.state.failed ? <TabFailed onRetry={this.retry} /> : this.props.children;
  }
}
