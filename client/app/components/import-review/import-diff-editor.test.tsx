import { act, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ImportDiffEditor } from "@/components/import-review/import-diff-editor";

// Spies that run when Monaco's modules are first loaded, and the props the editor last got.
const monaco = vi.hoisted(() => ({
  loads: [] as string[],
  props: vi.fn(),
  theme: { resolvedTheme: "light" as string },
}));

vi.mock("@/lib/monaco-bundled", () => {
  monaco.loads.push("@/lib/monaco-bundled");
  return {};
});

vi.mock("@monaco-editor/react", () => {
  monaco.loads.push("@monaco-editor/react");
  return {
    DiffEditor: (props: { original: string; modified: string }) => {
      monaco.props(props);
      return (
        <div data-testid="mock-diff-editor">
          {props.original}|{props.modified}
        </div>
      );
    },
  };
});

vi.mock("@seliseblocks/genesis-os/hooks", () => ({ useTheme: () => monaco.theme }));

const renderEditor = (props: Partial<Parameters<typeof ImportDiffEditor>[0]> = {}) =>
  render(
    <ImportDiffEditor
      original="a"
      modified="b"
      language="json"
      height={280}
      originalAriaLabel="Current value of X"
      modifiedAriaLabel="Incoming value of X"
      {...props}
    />,
  );

const lastProps = () => monaco.props.mock.calls.at(-1)?.[0];

describe("ImportDiffEditor", () => {
  beforeEach(() => {
    monaco.props.mockClear();
    monaco.theme.resolvedTheme = "light";
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("loads Monaco only when rendered, bundled copy first, with a loading box of the diff's height (C12, H14)", async () => {
    expect(monaco.loads).toEqual([]);

    renderEditor();

    const box = screen.getByTestId("import-diff-editor").firstElementChild as HTMLElement;
    expect(box).toHaveStyle({ height: "280px" });
    expect(box).toHaveClass("rounded-lg", "border", "overflow-hidden");
    expect(screen.getByText("Loading diff…")).toBeInTheDocument();
    expect(await screen.findByTestId("mock-diff-editor")).toHaveTextContent("a|b");
    expect(monaco.loads).toEqual(["@/lib/monaco-bundled", "@monaco-editor/react"]);
  });

  it("passes the read-only, accessible, inline-when-narrow options (H11)", async () => {
    renderEditor({ language: "plaintext" });
    await screen.findByTestId("mock-diff-editor");

    expect(lastProps()).toMatchObject({
      language: "plaintext",
      original: "a",
      modified: "b",
      options: {
        readOnly: true,
        renderSideBySide: true,
        minimap: { enabled: false },
        scrollBeyondLastLine: false,
        automaticLayout: true,
        fontSize: 12,
        originalAriaLabel: "Current value of X",
        modifiedAriaLabel: "Incoming value of X",
        useInlineViewWhenSpaceIsLimited: true,
        renderSideBySideInlineBreakpoint: 900,
        hideUnchangedRegions: {
          enabled: true,
          contextLineCount: 3,
          minimumLineCount: 3,
          revealLineCount: 20,
        },
      },
    });
  });

  describe("accessible names of the two editors", () => {
    // Monaco's EditorOption.ariaLabel, as the mounted monaco instance exposes it.
    const ARIA_LABEL = 4;
    const monacoApi = { editor: { EditorOption: { ariaLabel: ARIA_LABEL } } };

    /** An inner editor with Monaco's ariaLabel option and its change event. */
    const innerEditor = () => {
      let ariaLabel = "";
      const listeners: Array<(event: { hasChanged: (option: number) => boolean }) => void> = [];
      return {
        get ariaLabel() {
          return ariaLabel;
        },
        getOption: () => ariaLabel,
        updateOptions: (options: { ariaLabel?: string }) => {
          if (options.ariaLabel === undefined || options.ariaLabel === ariaLabel) return;
          ariaLabel = options.ariaLabel;
          listeners.forEach((listener) =>
            listener({ hasChanged: (option) => option === ARIA_LABEL }),
          );
        },
        onDidChangeConfiguration: (
          listener: (event: { hasChanged: (option: number) => boolean }) => void,
        ) => {
          listeners.push(listener);
          return { dispose: () => undefined };
        },
      };
    };

    const mount = () => {
      const original = innerEditor();
      const modified = innerEditor();
      const diffEditor = { getOriginalEditor: () => original, getModifiedEditor: () => modified };
      act(() => lastProps().onMount(diffEditor, monacoApi));
      return { original, modified };
    };

    it("names each side on mount and keeps the name when Monaco's option sync clears it", async () => {
      renderEditor();
      await screen.findByTestId("mock-diff-editor");
      const { original, modified } = mount();

      expect(original.ariaLabel).toBe("Current value of X");
      expect(modified.ariaLabel).toBe("Incoming value of X");

      // Monaco 0.52 re-syncs the inner editors on layout changes and writes an empty ariaLabel.
      original.updateOptions({ ariaLabel: "" });
      modified.updateOptions({ ariaLabel: "" });

      expect(original.ariaLabel).toBe("Current value of X");
      expect(modified.ariaLabel).toBe("Incoming value of X");
    });

    it("keeps the newest names after the labels change", async () => {
      const view = renderEditor();
      await screen.findByTestId("mock-diff-editor");
      const { original, modified } = mount();

      view.rerender(
        <ImportDiffEditor
          original="a"
          modified="b"
          language="json"
          height={280}
          originalAriaLabel="Current value of Y"
          modifiedAriaLabel="Incoming value of Y"
        />,
      );
      original.updateOptions({ ariaLabel: "" });
      modified.updateOptions({ ariaLabel: "" });

      expect(original.ariaLabel).toBe("Current value of Y");
      expect(modified.ariaLabel).toBe("Incoming value of Y");
    });
  });

  it.each([
    ["dark", "vs-dark"],
    ["light", "vs"],
  ])("uses the %s console theme as Monaco's %s (H12)", async (resolved, expected) => {
    monaco.theme.resolvedTheme = resolved;
    renderEditor();
    await screen.findByTestId("mock-diff-editor");
    expect(lastProps()).toMatchObject({ theme: expected });
  });

  it("shows new texts when its values change", async () => {
    const view = renderEditor();
    await screen.findByTestId("mock-diff-editor");
    view.rerender(
      <ImportDiffEditor
        original="c"
        modified="d"
        language="json"
        height={280}
        originalAriaLabel="Current value of X"
        modifiedAriaLabel="Incoming value of X"
      />,
    );
    expect(screen.getByTestId("mock-diff-editor")).toHaveTextContent("c|d");
  });

  it("switches the caption to the inline cue at 900px of measured width or less, as Monaco does (H13)", async () => {
    let report: ResizeObserverCallback = () => undefined;
    const disconnect = vi.fn();
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(callback: ResizeObserverCallback) {
          report = callback;
        }
        observe() {}
        unobserve() {}
        disconnect = disconnect;
      },
    );
    const resize = (width: number) =>
      act(() =>
        report(
          [{ contentRect: { width } } as ResizeObserverEntry],
          {} as unknown as ResizeObserver,
        ),
      );

    const view = renderEditor();
    await screen.findByTestId("mock-diff-editor");
    expect(screen.getByText("Left: mine (here now), right: incoming (file)")).toBeInTheDocument();

    resize(360);
    expect(
      screen.getByText("Lines marked − are mine (here now), lines marked + are incoming (file)"),
    ).toBeInTheDocument();

    resize(900);
    expect(
      screen.getByText("Lines marked − are mine (here now), lines marked + are incoming (file)"),
    ).toBeInTheDocument();

    resize(901);
    expect(screen.getByText("Left: mine (here now), right: incoming (file)")).toBeInTheDocument();

    view.unmount();
    expect(disconnect).toHaveBeenCalled();
  });
});
