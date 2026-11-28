import type { DiffEditorProps, DiffOnMount } from "@monaco-editor/react";
import { useT } from "@seliseblocks/genesis-os";
import { useTheme } from "@seliseblocks/genesis-os/hooks";
import {
  type ComponentType,
  lazy,
  Suspense,
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

/** At or below this editor width Monaco shows the diff inline; set explicitly so the caption can follow it. */
const INLINE_BREAKPOINT = 900;

/** Unchanged lines fold away like a code review diff: 3 lines of context, a bar to reveal the rest. */
const HIDE_UNCHANGED_REGIONS = {
  enabled: true,
  contextLineCount: 3,
  minimumLineCount: 3,
  revealLineCount: 20,
};

type InnerEditor = ReturnType<Parameters<DiffOnMount>[0]["getOriginalEditor"]>;

/**
 * Keeps an inner editor's accessible name. Monaco 0.52 applies `originalAriaLabel`/`modifiedAriaLabel` only when
 * the editors are created; its option sync re-runs on layout changes (such as the inline breakpoint) and then
 * writes an empty `ariaLabel`, which leaves the textarea unnamed. Put the label back whenever it changes.
 */
const pinAriaLabel = (
  editor: InnerEditor,
  ariaLabelOption: Parameters<InnerEditor["getOption"]>[0],
  label: () => string,
) => {
  const apply = () => {
    if (editor.getOption(ariaLabelOption) !== label()) editor.updateOptions({ ariaLabel: label() });
  };
  apply();
  // Disposed with the editor.
  editor.onDidChangeConfiguration((event) => {
    if (event.hasChanged(ariaLabelOption)) apply();
  });
};

const DiffLoadFailed = () => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <p role="alert" className="flex h-full items-center justify-center p-3 text-xs text-error">
      {t("IMPORT_DIFF_EDITOR.LOAD_FAILED")}
    </p>
  );
};

/**
 * Monaco is loaded only when the first diff is shown: the console's bundled copy first (the CSP blocks the CDN
 * default), then the React wrapper. A failed chunk load shows a message in place of the diff instead of throwing,
 * so the rest of the review stays usable.
 */
const LazyDiffEditor = lazy(async (): Promise<{ default: ComponentType<DiffEditorProps> }> => {
  try {
    await import("@/lib/monaco-bundled");
    const { DiffEditor } = await import("@monaco-editor/react");
    return { default: DiffEditor };
  } catch (error) {
    console.error("The diff editor could not be loaded:", error);
    return { default: DiffLoadFailed };
  }
});

type ImportDiffEditorProps = {
  original: string;
  modified: string;
  language: "json" | "plaintext";
  /** The editor box height in pixels; the editor scrolls inside it. */
  height: number;
  originalAriaLabel: string;
  modifiedAriaLabel: string;
};

/** Mine against incoming as one read-only Monaco diff, side by side when there is room, inline otherwise. */
export const ImportDiffEditor = ({
  original,
  modified,
  language,
  height,
  originalAriaLabel,
  modifiedAriaLabel,
}: ImportDiffEditorProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const { resolvedTheme } = useTheme();
  const boxRef = useRef<HTMLDivElement>(null);
  // Unknown until measured: Monaco starts side by side, so the caption does too.
  const [width, setWidth] = useState<number | null>(null);

  useEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const observer = new ResizeObserver((entries) => {
      const entry = entries.at(-1);
      if (entry) setWidth(entry.contentRect.width);
    });
    observer.observe(box);
    return () => observer.disconnect();
  }, []);

  const options = useMemo<DiffEditorProps["options"]>(
    () => ({
      readOnly: true,
      renderSideBySide: true,
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      automaticLayout: true,
      fontSize: 12,
      originalAriaLabel,
      modifiedAriaLabel,
      useInlineViewWhenSpaceIsLimited: true,
      renderSideBySideInlineBreakpoint: INLINE_BREAKPOINT,
      hideUnchangedRegions: HIDE_UNCHANGED_REGIONS,
    }),
    [originalAriaLabel, modifiedAriaLabel],
  );

  // The latest labels, read by the pinned editors without re-mounting them. A layout effect runs before the
  // editor wrapper's own option update (a passive effect), so a new label is never overwritten by the old one.
  const labels = useRef({ original: originalAriaLabel, modified: modifiedAriaLabel });
  useLayoutEffect(() => {
    labels.current = { original: originalAriaLabel, modified: modifiedAriaLabel };
  }, [originalAriaLabel, modifiedAriaLabel]);
  const handleMount = useCallback<DiffOnMount>((diffEditor, monaco) => {
    const ariaLabelOption = monaco.editor.EditorOption.ariaLabel;
    pinAriaLabel(diffEditor.getOriginalEditor(), ariaLabelOption, () => labels.current.original);
    pinAriaLabel(diffEditor.getModifiedEditor(), ariaLabelOption, () => labels.current.modified);
  }, []);

  const inline = width !== null && width <= INLINE_BREAKPOINT;
  return (
    <div className="min-w-0" data-testid="import-diff-editor">
      <div ref={boxRef} className="overflow-hidden rounded-lg border" style={{ height }}>
        <Suspense
          fallback={
            <div className="flex h-full items-center justify-center text-xs text-muted-foreground">
              {t("IMPORT_DIFF_EDITOR.LOADING_DIFF")}
            </div>
          }
        >
          <LazyDiffEditor
            height="100%"
            language={language}
            theme={resolvedTheme === "dark" ? "vs-dark" : "vs"}
            original={original}
            modified={modified}
            options={options}
            onMount={handleMount}
          />
        </Suspense>
      </div>
      <p className="mt-1 text-[11px] text-muted-foreground">
        {inline
          ? t("IMPORT_DIFF_EDITOR.CAPTION_INLINE")
          : t("IMPORT_DIFF_EDITOR.CAPTION_SIDE_BY_SIDE")}
      </p>
    </div>
  );
};
