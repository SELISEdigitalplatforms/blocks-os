import type { ComponentType } from "react";

/** A tool (Runs, Events, Logs) as an editor tab: its page fills the tab and scrolls inside it. */
export const toolPage = (Content: ComponentType) => {
  const ToolPage = () => (
    <div className="wb-tool">
      <Content />
    </div>
  );
  return ToolPage;
};
