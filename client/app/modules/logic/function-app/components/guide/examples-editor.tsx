import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ExampleIcon } from "@/modules/logic/function-app/components/guide/example-icons";
import { GUIDE_TABS } from "@/modules/logic/function-app/components/guide/guide-tabs";
import { useExample } from "@/modules/logic/function-app/components/guide/use-example";
import { openEditor } from "@/modules/logic/function-app/components/workbench/extensions";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { EXAMPLE_CATEGORIES, searchExamples, type ExampleCategory } from "@/modules/logic/function-app/constants/guide-examples";

type CategoryFilter = ExampleCategory | "all";

export const categoryKey = (category: ExampleCategory) => `GUIDE.CATEGORY_${category.toUpperCase()}`;

/** EXAMPLES page: ten ready-made functions; "Use this example" adds its files, "Preview" opens it read only. */
export const ExamplesEditor = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState("");
  const [category, setCategory] = useState<CategoryFilter>("all");
  const example = useExample();
  const shown = searchExamples(text).filter((item) => category === "all" || item.category === category);

  return (
    <div className="wbx-page">
      <h1>{t("GUIDE.EXAMPLES")}</h1>
      <p className="wbx-muted">{t("GUIDE.EXAMPLES_TEXT")}</p>
      <div style={{ display: "flex", flexWrap: "wrap", alignItems: "center", gap: 10 }}>
        <div className="wbx-filter" style={{ width: 260 }}>
          <input type="search" value={text} aria-label={t("GUIDE.SEARCH_EXAMPLES")} placeholder={t("GUIDE.SEARCH_EXAMPLES")} onChange={(event) => setText(event.target.value)} />
        </div>
        <div className="wbx-toolbar" style={{ padding: 0 }}>
          {(["all", ...EXAMPLE_CATEGORIES] as const).map((item) => (
            <button key={item} type="button" className="wbx-chip" aria-pressed={category === item} onClick={() => setCategory(item)}>
              {item === "all" ? t("GUIDE.CATEGORY_ALL") : t(categoryKey(item))}
            </button>
          ))}
        </div>
      </div>
      {shown.length === 0 && <p className="wbx-empty">{t("GUIDE.NO_RESULTS")}</p>}
      <div className="wbx-cards">
        {shown.map((item) => {
          return (
            <div key={item.id} className="wbx-card">
              <div style={{ display: "flex", alignItems: "center" }}>
                <ExampleIcon category={item.category} className="h-5 w-5" />
                <span className="wbx-tag" style={{ marginLeft: "auto" }}>
                  {t(categoryKey(item.category))}
                </span>
              </div>
              <div className="wbx-card-title">{item.title}</div>
              <p className="wbx-muted" style={{ margin: 0 }}>
                {item.summary}
              </p>
              <div className="wbx-card-actions">
                <button type="button" className="wbx-btn wbx-btn-primary" disabled={!example.ready || example.isPending} onClick={() => example.use(item)}>
                  {t("GUIDE.USE_EXAMPLE")}
                </button>
                <button type="button" className="wbx-btn" onClick={() => openEditor(GUIDE_TABS.PREVIEW, item.id)}>
                  {t("GUIDE.PREVIEW")}
                </button>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
};
