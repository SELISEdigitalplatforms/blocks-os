import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const seen: { props: Record<string, unknown> | null } = { props: null };
vi.mock("@monaco-editor/react", () => ({
  default: (props: Record<string, unknown>) => {
    seen.props = props;
    return <div data-testid="monaco" />;
  },
  DiffEditor: () => null,
}));
vi.mock("@/modules/logic/function-app/components/problems/monaco-bridge", () => ({
  installSdkTypes: vi.fn(),
}));

import { forgetFormatters } from "@/modules/logic/function-app/components/workspace-editor/format";
import { forgetNavigation } from "@/modules/logic/function-app/components/workspace-editor/code-navigation";
import { WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";

const fakeMonaco = () => ({
  languages: {
    registerDocumentFormattingEditProvider: vi.fn(),
    registerDocumentRangeFormattingEditProvider: vi.fn(),
    registerCodeActionProvider: vi.fn(),
    registerRenameProvider: vi.fn(),
  },
  editor: { registerCommand: vi.fn(), registerEditorOpener: vi.fn() },
});

describe("WorkspaceEditor formatting setup", () => {
  beforeEach(() => {
    forgetFormatters();
    forgetNavigation();
  });

  it("TwoSpaceOptions_NoFormatOnTypeOrPaste_AndFormattersRegisteredBeforeMount", () => {
    renderWithProviders(<WorkspaceEditor path="functions/a.ts" language="typescript" value="" />);
    const options = seen.props?.options as Record<string, unknown>;
    expect(options).toMatchObject({
      tabSize: 2,
      insertSpaces: true,
      detectIndentation: false,
      formatOnType: false,
      formatOnPaste: false,
    });

    const monaco = fakeMonaco();
    (seen.props?.beforeMount as (m: unknown) => void)(monaco);
    expect(monaco.languages.registerDocumentFormattingEditProvider).toHaveBeenCalledWith(
      "typescript",
      expect.anything(),
    );
    expect(monaco.languages.registerDocumentFormattingEditProvider).toHaveBeenCalledWith(
      "json",
      expect.anything(),
    );
  });

  it("ReadOnlyEditor_PassesReadOnlyToMonaco_WhichHidesTheFormatActions", () => {
    renderWithProviders(
      <WorkspaceEditor path="package.json" language="json" value="{}" readOnly />,
    );
    expect(seen.props?.options).toMatchObject({ readOnly: true });
  });

  it("TheTypeScriptServiceResolvesImportsLikeTheBuilder_AndKnowsEveryFileModel", () => {
    renderWithProviders(
      <WorkspaceEditor path="functions/a.ts" language="typescript" value="" navigation />,
    );
    const monaco = fakeMonaco();
    const defaults = {
      setCompilerOptions: vi.fn(),
      setDiagnosticsOptions: vi.fn(),
      setEagerModelSync: vi.fn(),
      addExtraLib: vi.fn(),
    };
    Object.assign(monaco.languages, {
      typescript: {
        typescriptDefaults: defaults,
        ScriptTarget: { ESNext: 99 },
        ModuleKind: { ESNext: 99 },
        ModuleResolutionKind: { NodeJs: 2 },
      },
    });
    (seen.props?.beforeMount as (m: unknown) => void)(monaco);

    expect(defaults.setCompilerOptions).toHaveBeenCalledWith(
      expect.objectContaining({ baseUrl: "file:///", paths: { "@lib/*": ["lib/*"] } }),
    );
    // Node globals (Buffer, process, NodeJS.*) are typed in the build, not in the browser: no false errors in the editor
    expect(defaults.setDiagnosticsOptions).toHaveBeenCalledWith(
      expect.objectContaining({ diagnosticCodesToIgnore: expect.arrayContaining([2580, 2591, 2503]) }),
    );
    expect(defaults.setEagerModelSync).toHaveBeenCalledWith(true);
    expect(monaco.editor.registerEditorOpener).toHaveBeenCalledTimes(1);
    expect(monaco.languages.registerRenameProvider).toHaveBeenCalledWith(
      { language: "typescript", exclusive: true },
      expect.anything(),
    );
  });
});
