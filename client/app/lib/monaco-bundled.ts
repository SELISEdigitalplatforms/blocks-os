import { loader } from "@monaco-editor/react";
import * as monaco from "monaco-editor";
import EditorWorker from "monaco-editor/esm/vs/editor/editor.worker?worker";
import JsonWorker from "monaco-editor/esm/vs/language/json/json.worker?worker";
import TsWorker from "monaco-editor/esm/vs/language/typescript/ts.worker?worker";

/**
 * Monaco from our own bundle instead of the jsdelivr CDN default, which the server CSP (`script-src 'self'`) blocks. The one
 * setup for the whole console (data's GraphQL and REST playgrounds, logic's code editors): `@monaco-editor/react` keeps a
 * single loader, so two modules configuring it differently would race. Import it before the first editor mounts, from a
 * lazy chunk only: it pulls in Monaco itself and its workers.
 *
 * Workers: JSON for `json`, the TypeScript service for `javascript` and `typescript` (the function and workflow code
 * editors' IntelliSense), the base editor worker for everything else.
 */
self.MonacoEnvironment = {
  getWorker: (_id: string, label: string) => {
    if (label === "json") return new JsonWorker();
    if (label === "typescript" || label === "javascript") return new TsWorker();
    return new EditorWorker();
  },
};

loader.config({ monaco });
