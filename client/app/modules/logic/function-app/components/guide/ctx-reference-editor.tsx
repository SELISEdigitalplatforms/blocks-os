import { useState } from "react";
import { CornerDownLeft } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { CodeBox } from "@/modules/logic/function-app/components/guide/code-box";
import { useGuideStore } from "@/modules/logic/function-app/components/guide/guide-store";
import { insertAtCursor, insertTarget } from "@/modules/logic/function-app/components/guide/insert-at-cursor";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { errorHelp } from "@/modules/logic/function-app/constants/guide-errors";
import { CTX_GROUPS, CTX_ITEMS, itemById, searchItems, type ICtxItem } from "@/modules/logic/function-app/constants/guide-reference";

const Detail = ({ item }: Readonly<{ item: ICtxItem }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  // Re-read when tabs open or close, so the button knows whether a code file is there to write into.
  const canInsert = useEditorStore(() => insertTarget() !== null);
  return (
    <div className="wbx-ref-detail">
      <div className="wbx-ref-name">
        <code>{item.name}</code>
        <span className="wbx-tag">{item.tag}</span>
        <span style={{ marginLeft: "auto", display: "flex", gap: 6 }}>
          <button
            type="button"
            className="wbx-btn wbx-btn-primary"
            disabled={!canInsert}
            title={canInsert ? undefined : t("GUIDE.INSERT_NEEDS_FILE")}
            onClick={() => insertAtCursor(item.insert ?? item.example)}
          >
            <CornerDownLeft className="h-3.5 w-3.5" />
            <span>{t("GUIDE.INSERT")}</span>
          </button>
        </span>
      </div>
      <p>{item.meaning}</p>
      <CodeBox title={t("GUIDE.SIGNATURE")} code={item.signature.join("\n")} />
      {item.members && (
        <>
          <h2>{t("GUIDE.MEMBERS")}</h2>
          <div className="wbx-chips">
            {item.members.map((member) => (
              <code key={member}>{member}</code>
            ))}
          </div>
        </>
      )}
      {item.limits && (
        <>
          <h2>{t("GUIDE.LIMITS_TITLE")}</h2>
          <dl className="wbx-limits">
            {item.limits.map((limit) => (
              <div key={limit.label} style={{ display: "contents" }}>
                <dt>{limit.label}</dt>
                <dd>{limit.value}</dd>
              </div>
            ))}
          </dl>
        </>
      )}
      <CodeBox title={t("GUIDE.EXAMPLE")} code={item.example} />
      {item.errors && (
        <>
          <h2>{t("GUIDE.ERRORS")}</h2>
          <dl className="wbx-limits">
            {item.errors.map((code) => (
              <div key={code} style={{ display: "contents" }}>
                <dt className="wbx-mono">{code}</dt>
                <dd>{errorHelp(code).plain}</dd>
              </div>
            ))}
          </dl>
        </>
      )}
    </div>
  );
};

/** CTX REFERENCE page: every `ctx` member by group; a detail page per item with signature, limits, example, errors. */
export const CtxReferenceEditor = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { referenceItem, showItem } = useGuideStore();
  const [text, setText] = useState("");
  const matches = new Set(searchItems(text).map((item) => item.id));
  const item = itemById(referenceItem) ?? CTX_ITEMS[0];

  return (
    <div className="wbx-ref">
      <nav className="wbx-ref-nav" aria-label={t("GUIDE.REFERENCE")}>
        {CTX_GROUPS.map((group) => {
          const shown = CTX_ITEMS.filter((entry) => entry.group === group.id && matches.has(entry.id));
          if (shown.length === 0) return null;
          return (
            <div key={group.id}>
              <div className="wbx-ref-nav-head">{group.title}</div>
              {shown.map((entry) => (
                <button key={entry.id} type="button" className="wbx-ref-item" data-selected={entry.id === item.id} onClick={() => showItem(entry.id)}>
                  {entry.name}
                </button>
              ))}
            </div>
          );
        })}
      </nav>
      <div className="wbx-ref-main">
        <div className="wbx-page-search">
          <div style={{ flex: 1 }}>
            <input type="search" value={text} aria-label={t("GUIDE.SEARCH_CTX")} placeholder={t("GUIDE.SEARCH_CTX")} onChange={(event) => setText(event.target.value)} />
          </div>
          <span className="wbx-muted wbx-small wbx-mono">{t("GUIDE.FROM_SDK")}</span>
        </div>
        <Detail key={item.id} item={item} />
      </div>
    </div>
  );
};
