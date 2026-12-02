import { useState, type ReactNode } from "react";
import { Check } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { ExampleIcon } from "@/modules/logic/function-app/components/guide/example-icons";
import { categoryKey } from "@/modules/logic/function-app/components/guide/examples-editor";
import { useExample } from "@/modules/logic/function-app/components/guide/use-example";
import type { IEditorTabProps } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { monacoThemeName } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { exampleById, PREVIEW_FOLDER, type IExample } from "@/modules/logic/function-app/constants/guide-examples";
import { triggerName } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { exampleFacts, planExample } from "@/modules/logic/function-app/utils/example-ops";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { presentFiles } from "@/modules/logic/function-app/utils/workspace";

const BORDER = "1px solid var(--vs-border)";

type PreviewTab = "code" | "settings";

const Fact = ({ title, children }: Readonly<{ title: string; children: ReactNode }>) => (
  <div style={{ padding: "8px 0", borderBottom: BORDER }}>
    <div style={{ fontWeight: 600 }}>{title}</div>
    <div className="wbx-muted">{children}</div>
  </div>
);

const none = (items: readonly string[], text: string) => (items.length > 0 ? items.join(", ") : text);

const Facts = ({ example, codePath }: Readonly<{ example: IExample; codePath: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const facts = exampleFacts(example);
  const noneText = t("GUIDE.NONE");
  const triggers = facts.triggers.map((trigger) => (trigger.includes(" ") ? trigger : triggerName(trigger)));
  return (
    <>
      <h2 className="wbx-ref-nav-head" style={{ padding: 0, margin: "0 0 4px" }}>
        {t("GUIDE.WHAT_IT_ADDS")}
      </h2>
      <Fact title={t("GUIDE.FACT_FILE")}>
        <span className="wbx-mono">{codePath}</span> <span className="wbx-tag">{t("GUIDE.NEW")}</span>
      </Fact>
      <Fact title={t("GUIDE.FACT_STARTS")}>{none(triggers, noneText)}</Fact>
      <Fact title={t("GUIDE.FACT_WHO")}>{facts.visibility === "public" ? t("GUIDE.WHO_PUBLIC") : t("GUIDE.WHO_SIGNED_IN")}</Fact>
      <Fact title={t("GUIDE.FACT_COLLECTIONS")}>{none(facts.collections, noneText)}</Fact>
      <Fact title={t("GUIDE.FACT_PACKAGES")}>{none(facts.packages, noneText)}</Fact>
      <Fact title={t("GUIDE.FACT_SECRETS")}>{none([...facts.secrets, ...facts.config], noneText)}</Fact>
      {example.notes.map((note) => (
        <p key={note} className="wbx-muted wbx-small" style={{ margin: "8px 0 0" }}>
          {note}
        </p>
      ))}
    </>
  );
};

/** One example, read only: its code (with hover docs), its settings file, what it adds, and Use this example. */
export const ExamplePreviewEditor = ({ tab, groupIndex }: Readonly<IEditorTabProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { theme } = useWorkbenchTheme();
  const { data: workspace } = useWorkspace();
  const close = useEditorStore((state) => state.close);
  const [view, setView] = useState<PreviewTab>("code");
  const example = useExample();
  const item = exampleById(tab.target);
  if (!item) return <div className="wb-editor-empty">{t("GUIDE.EXAMPLE_GONE")}</div>;

  const plan = planExample(item, presentFiles(workspace).map((file) => file.path));
  const settingsText = plan.ops[1].content ?? "";
  const shown = view === "code" ? { path: plan.codePath, text: item.code, language: "typescript" as const } : { path: plan.settingsPath, text: settingsText, language: "json" as const };

  return (
    <div className="wb-editor-body">
      <div className="wbx-toolbar" style={{ padding: "8px 14px", gap: 10, borderBottom: BORDER }}>
        <ExampleIcon category={item.category} className="h-4 w-4" />
        <strong>{item.title}</strong>
        <span className="wbx-tag">{t(categoryKey(item.category))}</span>
        <span className="wbx-muted">{t("GUIDE.READ_ONLY")}</span>
        <span role="tablist" style={{ marginLeft: "auto", display: "flex" }}>
          {(["code", "settings"] as const).map((name) => (
            <button key={name} type="button" role="tab" className="wbx-preview-tab" aria-selected={view === name} onClick={() => setView(name)}>
              {t(name === "code" ? "GUIDE.TAB_CODE" : "GUIDE.TAB_SETTINGS")}
            </button>
          ))}
        </span>
      </div>
      <div style={{ display: "flex", flex: 1, minHeight: 0 }}>
        <div style={{ flex: 1, minWidth: 0 }}>
          <WorkspaceEditor
            key={shown.path}
            path={`${PREVIEW_FOLDER}/${shown.path}`}
            language={shown.language}
            value={shown.text}
            readOnly
            ariaLabel={shown.path}
            theme={monacoThemeName(theme.id)}
            options={{ minimap: { enabled: false }, fontSize: 13 }}
          />
        </div>
        <aside style={{ flex: "none", width: 280, overflow: "auto", padding: "12px 16px", borderLeft: BORDER, background: "var(--vs-side)" }}>
          <Facts example={item} codePath={plan.codePath} />
          <div className="wbx-actions">
            <button type="button" className="wbx-btn wbx-btn-primary" disabled={!example.ready || example.isPending} onClick={() => example.use(item)}>
              <Check className="h-3.5 w-3.5" />
              <span>{t("GUIDE.USE_EXAMPLE")}</span>
            </button>
            <button type="button" className="wbx-btn" onClick={() => close(groupIndex, tab.id)}>
              {t("GUIDE.CLOSE")}
            </button>
          </div>
          <p className="wbx-muted wbx-small">{t("GUIDE.NOTHING_LIVE")}</p>
        </aside>
      </div>
    </div>
  );
};
