"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { useGetProject } from "@/hooks/use-project";
import { useProjectStore, type TFunction } from "@seliseblocks/genesis-os";
import type { EditorProps } from "@monaco-editor/react";
import { isListType, isNonNullType, isObjectType } from "graphql";
import { Keyboard, Play } from "lucide-react";
import type { editor, IDisposable, languages, Position } from "monaco-editor";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  useExecuteGraphQL,
  useGraphQLIntrospection,
  useRawIntrospectionQuery,
  useSchemaList,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import type { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { LOGICAL_OPERATOR_FIELDS } from "@/modules/data/data-gateway/utils/graphql-constants";
import {
  detectCurrentFieldName,
  detectOperationContext,
  getArgumentSuggestions,
  getFieldSuggestions,
  getFullMutationSnippets,
  getFullQuerySnippets,
  getInputFieldSuggestions,
  getMutationSuggestions,
  getQuerySuggestions,
  resolveInputBlockPath,
  resolveInputObjectTypeAtCursor,
  type IntrospectionSuggestion,
} from "@/modules/data/data-gateway/utils/introspection-utils";
import { SchemasDrawer } from "@/modules/data/data-gateway/components/graphql-playground/schemas-drawer";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { PlaygroundMonacoEditor as GraphqlMonacoEditor } from "@/modules/data/data-gateway/components/playground/monaco-editor";

const GRAPHQL_PLAYGROUND_PAGE_MUTATION_SCHEMANAME = "GRAPHQL_PLAYGROUND_PAGE.MUTATION_SCHEMANAME";
const GRAPHQL_PLAYGROUND_PAGE_RESPONSE = "GRAPHQL_PLAYGROUND_PAGE.RESPONSE";

// Monaco command ids and the query editor's context key, registered by the page (see the
// registration effect in GraphQLPlaygroundPage).
const RUN_OPERATION_COMMAND = "graphql-playground.run-operation";
const INSERT_NEWLINE_COMMAND = "graphql-playground.insert-newline";
const EXECUTE_COMMAND = "graphql-playground.execute";
const QUERY_EDITOR_CONTEXT_KEY = "graphqlPlaygroundQueryEditor";

interface ResponseTab {
  id: string;
  name: string;
  content: string;
}

const MAX_NESTING_DEPTH = 30;

/** The hover text of a field suggestion in the query editor: its type, and whether it is a nested DTO. */
const fieldSuggestionText = (
  field: { type: string; isArray?: boolean },
  isDto: boolean,
  t: TFunction,
) => {
  const arraySuffix = field.isArray ? "[]" : "";
  if (isDto) {
    return {
      documentation: `${field.type}${arraySuffix}${t("GRAPHQL_PLAYGROUND_PAGE.NESTED_DTO")}`,
      detail: t("GRAPHQL_PLAYGROUND_PAGE.DTO_TYPE", { type: field.type }),
    };
  }
  return {
    documentation: `${field.type}${arraySuffix}`,
    detail: t("GRAPHQL_PLAYGROUND_PAGE.FIELD_TYPE", { type: field.type }),
  };
};

type GraphQLWorkspaceProps = {
  /** The starting query, from a playground handoff; read once on mount. */
  initialQuery?: string;
  /** The Schemas drawer's open state, owned by the playground shell, which renders its button. */
  schemasOpen: boolean;
  onSchemasOpenChange: (open: boolean) => void;
};

/** The GraphQL tab of the playground: query editor and response panels, plus the Schemas drawer. */
export const GraphQLWorkspace = ({
  initialQuery,
  schemasOpen: isSchemasDrawerOpen,
  onSchemasOpenChange: setIsSchemasDrawerOpen,
}: GraphQLWorkspaceProps) => {
  const { t } = useT("data.gateway.schema");
  const [query, setQuery] = useState(initialQuery ?? "");
  const [responses, setResponses] = useState<ResponseTab[]>([]);
  const [activeResponseTab, setActiveResponseTab] = useState<string>("");
  const editorRef = useRef<editor.IStandaloneCodeEditor | null>(null);
  const completionDisposableRef = useRef<IDisposable | null>(null);
  const selectedProject = useProjectStore().selectedProject;
  const { setSelectedProject } = useProjectStore();
  const { data: projectData } = useGetProject();
  const projectKey = selectedProject?.tenantId || "";
  const projectShortKey = selectedProject?.tenantSlug || "";

  useEffect(() => {
    if (projectData?.data && selectedProject?.itemId === projectData.data.itemId) {
      setSelectedProject(projectData.data);
    }
  }, [projectData, selectedProject?.itemId, setSelectedProject]);
  const [monacoTheme, setMonacoTheme] = useState<NonNullable<EditorProps["theme"]>>(() =>
    typeof document !== "undefined" && document.documentElement.classList.contains("dark")
      ? "vs-dark"
      : "light",
  );

  useEffect(() => {
    const resolveTheme = () =>
      document.documentElement.classList.contains("dark") ? "vs-dark" : "light";

    const observer = new MutationObserver(() => {
      setMonacoTheme(resolveTheme());
    });

    observer.observe(document.documentElement, {
      attributes: true,
      attributeFilter: ["class"],
    });

    return () => observer.disconnect();
  }, []);

  const { mutateAsync: executeGraphQL, isPending: isLoading } = useExecuteGraphQL();
  const { data: schemasIntrospectionData, isPending: isSchemasIntrospectionPending } =
    useRawIntrospectionQuery({
      projectKey,
      enabled: !!projectKey,
    });

  const isSchemasDrawerLoading =
    isSchemasDrawerOpen &&
    !!projectShortKey &&
    (isSchemasIntrospectionPending || schemasIntrospectionData === undefined);

  const handleUseQueryFromSchemas = useCallback(
    (queryText: string) => {
      setQuery(queryText);
      setIsSchemasDrawerOpen(false);
      setResponses([]);
      setActiveResponseTab("");
    },
    [setIsSchemasDrawerOpen],
  );

  // Fetch introspected schema for accurate autocompletion
  const { data: introspectedSchema } = useGraphQLIntrospection({
    projectShortKey,
    enabled: !!projectShortKey,
  });

  // Fetch entity schemas
  const { data: schemaListResponse } = useSchemaList({
    keyword: "",
    pageNo: 1,
    pageSize: 200,
    sortDescending: true,
    sortBy: "CreatedDate",
    projectKey,
    schemaType: "Entity",
  });

  // Fetch DTO schemas for nested type resolution
  const { data: dtoListResponse } = useSchemaList({
    keyword: "",
    pageNo: 1,
    pageSize: 200,
    sortDescending: true,
    sortBy: "CreatedDate",
    projectKey,
    schemaType: "DTO",
  });

  const schemas = useMemo(
    () => schemaListResponse?.data?.items || [],
    [schemaListResponse?.data?.items],
  );

  const dtoSchemas = useMemo(
    () => dtoListResponse?.data?.items || [],
    [dtoListResponse?.data?.items],
  );

  // Build DTO preview map with recursive resolution
  const dtoPreviewMap = useMemo(() => {
    const map = new Map<string, Record<string, unknown>>();

    // Create lookup map
    const schemaByName = new Map<string, ISchemaDetails>();
    dtoSchemas.forEach((item) => {
      if (item?.schemaName) {
        schemaByName.set(item.schemaName.trim(), item);
      }
    });

    // Recursive DTO structure builder
    const buildDtoStructure = (
      schemaName: string,
      visited: Set<string> = new Set(),
      depth: number = 0,
    ): Record<string, unknown> | null => {
      if (depth >= MAX_NESTING_DEPTH || visited.has(schemaName)) return null;

      const schema = schemaByName.get(schemaName);
      if (!schema) return null;

      visited.add(schemaName);
      const dtoFields: Record<string, unknown> = {};

      (schema.fields ?? []).forEach((field) => {
        if (!field?.name) return;

        const fieldTypeName = field.type?.trim();

        // Check if field type is another DTO
        if (fieldTypeName && schemaByName.has(fieldTypeName)) {
          if (visited.has(fieldTypeName)) return;

          const nestedStructure = buildDtoStructure(fieldTypeName, new Set(visited), depth + 1);

          if (nestedStructure) {
            dtoFields[field.name] = field.isArray ? [nestedStructure] : nestedStructure;
          }
        } else {
          // Primitive type
          dtoFields[field.name] = field.isArray ? [""] : "";
        }
      });

      visited.delete(schemaName);
      return dtoFields;
    };

    // Build map for all DTOs
    dtoSchemas.forEach((item) => {
      if (!item?.schemaName) return;
      const structure = buildDtoStructure(item.schemaName.trim());
      if (structure) {
        map.set(item.schemaName.trim(), structure);
      }
    });

    return map;
  }, [dtoSchemas]);

  // Monaco initialization state
  const [isMonacoReady, setIsMonacoReady] = useState(false);

  // Helper function to generate field snippets with nested DTO support
  const generateFieldSnippet = useCallback(
    (schema: ISchemaDetails): string => {
      if (!schema.fields || schema.fields.length === 0) {
        return "__typename";
      }

      // Helper to recursively format nested objects (similar to schema-preview-drawer)
      const formatNestedSelection = (
        obj: Record<string, unknown>,
        indentLevel: number,
      ): string[] => {
        const indent = "      ".repeat(indentLevel);
        const lines: string[] = [];

        if (Object.keys(obj).length === 0) {
          return [`${indent}__typename`];
        }

        Object.entries(obj).forEach(([key, value]) => {
          // Handle array of DTOs
          if (Array.isArray(value) && value.length > 0) {
            const firstItem = value[0];
            if (typeof firstItem === "object" && firstItem !== null) {
              lines.push(`${indent}${key} {`);
              const innerLines = formatNestedSelection(
                firstItem as Record<string, unknown>,
                indentLevel + 1,
              );
              lines.push(...innerLines);
              lines.push(`${indent}}`);
              return;
            }
          }

          // Handle single DTO object
          if (typeof value === "object" && value !== null && !Array.isArray(value)) {
            lines.push(`${indent}${key} {`);
            const innerLines = formatNestedSelection(
              value as Record<string, unknown>,
              indentLevel + 1,
            );
            lines.push(...innerLines);
            lines.push(`${indent}}`);
            return;
          }

          // Primitive field
          lines.push(`${indent}${key}`);
        });

        return lines;
      };

      // Build field list with nested DTOs
      const lines: string[] = [];
      schema.fields.forEach((field) => {
        const fieldTypeName = field.type?.trim();

        // Check if this field is a DTO (has nested object in preview data)
        if (fieldTypeName && dtoPreviewMap.has(fieldTypeName)) {
          const nestedStructure = dtoPreviewMap.get(fieldTypeName);
          if (nestedStructure) {
            lines.push(`${field.name} {`);
            const nestedLines = formatNestedSelection(nestedStructure, 1);
            lines.push(...nestedLines);
            lines.push("}");
          } else {
            lines.push(field.name);
          }
        } else {
          // Simple field
          lines.push(field.name);
        }
      });

      return lines.join("\n    ");
    },
    [dtoPreviewMap],
  );

  // Parse GraphQL operations from text
  const parseOperations = useCallback(
    (text: string) => {
      const operations: Array<{
        type: string;
        name: string;
        startLine: number;
        endLine: number;
        text: string;
      }> = [];
      const lines = text.split("\n");

      let currentOperation: {
        type: string;
        name: string;
        startLine: number;
        text: string;
      } | null = null;
      let braceDepth = 0;

      lines.forEach((line, index) => {
        const lineNumber = index + 1;

        // Detect operation start (query or mutation)
        const operationMatch = line.match(/^\s*(query|mutation)(?:\s+(\w+))?\s*\{/);

        if (operationMatch && braceDepth === 0) {
          currentOperation = {
            type: operationMatch[1],
            name: operationMatch[2] || t("GRAPHQL_PLAYGROUND_PAGE.UNNAMED"),
            startLine: lineNumber,
            text: line,
          };
          braceDepth = 1;
        } else if (currentOperation) {
          currentOperation.text += "\n" + line;

          // Count braces
          for (const char of line) {
            if (char === "{") braceDepth++;
            else if (char === "}") braceDepth--;
          }

          // Operation complete
          if (braceDepth === 0) {
            operations.push({
              ...currentOperation,
              endLine: lineNumber,
            });
            currentOperation = null;
          }
        }
      });

      return operations;
    },
    [t],
  );

  // Helper function to inject "mock-data" tag into insert operations
  const injectMockDataTag = useCallback((queryText: string): string => {
    // Only process insert operations
    if (!queryText.trim().match(/insert\w+\s*\(/i)) {
      return queryText;
    }

    // Step 1: Find the input: [ or input: { block
    const inputStartMatch = queryText.match(/(input\s*:\s*[{[])/i);
    if (!inputStartMatch || inputStartMatch.index === undefined) {
      return queryText;
    }

    const inputMarkerEnd = inputStartMatch.index + inputStartMatch[0].length;
    const isArray = queryText[inputMarkerEnd - 1] === "[";
    const openCharIndex = inputMarkerEnd - 1;

    // Track depth to find matching closing bracket/brace
    let depth = 1;
    let pos = openCharIndex + 1;
    const openChar = isArray ? "[" : "{";
    const closeChar = isArray ? "]" : "}";

    while (pos < queryText.length && depth > 0) {
      if (queryText[pos] === openChar) depth++;
      else if (queryText[pos] === closeChar) depth--;
      if (depth > 0) pos++;
    }

    if (depth !== 0) return queryText; // Malformed query

    const inputContent = queryText.substring(openCharIndex + 1, pos);

    // Helper: Process a single object to inject Tags
    const processSingleObject = (objStr: string): string => {
      let scanDepth = 0;
      let topLevelTagsStart = -1;
      let topLevelTagsEnd = -1;
      let k = 0;

      while (k < objStr.length) {
        const ch = objStr[k];

        if (ch === "{" || ch === "[") {
          scanDepth++;
          k++;
          continue;
        }

        if (ch === "}" || ch === "]") {
          scanDepth--;
          k++;
          continue;
        }

        if (scanDepth === 1) {
          const rest = objStr.substring(k);
          const tagsKeyMatch = rest.match(/^Tags\s*:\s*\[/i);

          if (tagsKeyMatch) {
            topLevelTagsStart = k;
            const bracketOpenOffset = tagsKeyMatch[0].lastIndexOf("[");
            let arrDepth = 1;
            let j = k + bracketOpenOffset + 1;

            while (j < objStr.length && arrDepth > 0) {
              if (objStr[j] === "[") arrDepth++;
              else if (objStr[j] === "]") arrDepth--;
              if (arrDepth > 0) j++;
            }

            topLevelTagsEnd = j + 1;
            break;
          }
        }

        k++;
      }

      if (topLevelTagsStart !== -1) {
        // Tags already exists — add "mock-data" if missing
        const tagsStr = objStr.substring(topLevelTagsStart, topLevelTagsEnd);
        const bracketOpen = tagsStr.indexOf("[");
        const arrayContent = tagsStr.substring(bracketOpen + 1, tagsStr.lastIndexOf("]"));
        const hasMockData =
          arrayContent.includes('"mock-data"') || arrayContent.includes("'mock-data'");

        if (hasMockData) return objStr;

        const existingTags = arrayContent.trim();
        const newTags = existingTags ? `${existingTags}, "mock-data"` : `"mock-data"`;
        const newTagsStr = `Tags: [${newTags}]`;

        return (
          objStr.substring(0, topLevelTagsStart) + newTagsStr + objStr.substring(topLevelTagsEnd)
        );
      } else {
        // Tags doesn't exist — inject it inside the object before closing brace
        const openingBraceIndex = objStr.indexOf("{");
        const closingBraceIndex = objStr.lastIndexOf("}");

        if (
          openingBraceIndex === -1 ||
          closingBraceIndex === -1 ||
          openingBraceIndex > closingBraceIndex
        ) {
          return objStr;
        }

        const innerContent = objStr.substring(openingBraceIndex + 1, closingBraceIndex);
        const hasFields = innerContent.trim().length > 0;
        const beforeClosing = objStr.substring(0, closingBraceIndex).trimEnd();
        const lastLine = beforeClosing.slice(beforeClosing.lastIndexOf("\n") + 1);
        const closingIndent = /^[ \t]*/.exec(lastLine)?.[0] ?? "  ";
        const fieldIndent = `${closingIndent}  `;
        const separator = hasFields ? "," : "";

        return `${beforeClosing}${separator}\n${fieldIndent}Tags: ["mock-data"]\n${closingIndent}}${objStr.substring(closingBraceIndex + 1)}`;
      }
    };

    let result: string;

    if (isArray) {
      // insertMany case: process each object in the array
      let arrayDepth = 0;
      let currentObjStart = -1;
      let processed = "";
      let i = 0;

      while (i < inputContent.length) {
        const ch = inputContent[i];

        if (ch === "{") {
          if (arrayDepth === 0) {
            currentObjStart = i;
          }
          arrayDepth++;
        } else if (ch === "}") {
          arrayDepth--;
          if (arrayDepth === 0 && currentObjStart !== -1) {
            const objStr = inputContent.substring(currentObjStart, i + 1);
            const processedObj = processSingleObject(objStr);
            processed += processedObj;
            currentObjStart = -1;
          } else if (arrayDepth === 0) {
            processed += ch;
          }
        } else {
          if (arrayDepth === 0) {
            processed += ch;
          }
        }

        i++;
      }

      result = `${queryText.substring(0, openCharIndex + 1)}${processed}${queryText.substring(pos)}`;
    } else {
      // Single insert case: process full object including braces
      const singleObject = queryText.substring(openCharIndex, pos + 1);
      const processedSingleObject = processSingleObject(singleObject);
      result = `${queryText.substring(0, openCharIndex)}${processedSingleObject}${queryText.substring(pos + 1)}`;
    }

    return result;
  }, []);

  // Execute a specific operation (used by CodeLens)
  const executeOperation = useCallback(
    async (operationText: string) => {
      try {
        // Inject mock-data tag for insert operations
        const modifiedQuery = injectMockDataTag(operationText);

        const data = await executeGraphQL({
          projectShortKey,
          query: modifiedQuery,
        });
        const responseContent = JSON.stringify(data, null, 2);

        // Create a single response tab - always use "Response" for single operations
        const newTab: ResponseTab = {
          id: `response-${Date.now()}`,
          name: t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE),
          content: responseContent,
        };

        setResponses([newTab]);
        setActiveResponseTab(newTab.id);
      } catch (error) {
        const errorContent = JSON.stringify({ error: String(error) }, null, 2);
        const newTab: ResponseTab = {
          id: `response-${Date.now()}`,
          name: t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE),
          content: errorContent,
        };

        setResponses([newTab]);
        setActiveResponseTab(newTab.id);
      }
    },
    [executeGraphQL, projectShortKey, injectMockDataTag, t],
  );

  // Register custom completion provider
  const handleEditorDidMount = (
    editorInstance: editor.IStandaloneCodeEditor,
    monaco: typeof import("monaco-editor"),
  ) => {
    editorRef.current = editorInstance;

    // Store monaco instance globally for later use
    (window as unknown as { monaco?: typeof import("monaco-editor") }).monaco = monaco;

    // Scopes the playground's keybinding rules to this editor: the read-only response
    // editors never set the key, so the shortcuts do not fire there.
    editorInstance.createContextKey(QUERY_EDITOR_CONTEXT_KEY, true);

    // Mark Monaco as ready
    setIsMonacoReady(true);
  };

  // Helper: convert IntrospectionSuggestion to Monaco CompletionItem
  const toMonacoItem = useCallback(
    (
      suggestion: IntrospectionSuggestion,
      monaco: typeof import("monaco-editor"),
      range: {
        startLineNumber: number;
        endLineNumber: number;
        startColumn: number;
        endColumn: number;
      },
    ): languages.CompletionItem => {
      const kindMap: Record<string, languages.CompletionItemKind> = {
        function: monaco.languages.CompletionItemKind.Function,
        field: monaco.languages.CompletionItemKind.Field,
        keyword: monaco.languages.CompletionItemKind.Keyword,
        variable: monaco.languages.CompletionItemKind.Variable,
        enum: monaco.languages.CompletionItemKind.Enum,
        class: monaco.languages.CompletionItemKind.Class,
      };

      return {
        label: suggestion.label,
        kind: kindMap[suggestion.kind] ?? monaco.languages.CompletionItemKind.Field,
        insertText: suggestion.insertText,
        insertTextRules: suggestion.isSnippet
          ? monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet
          : undefined,
        documentation: suggestion.documentation,
        detail: suggestion.detail,
        sortText: suggestion.sortText,
        range,
      };
    },
    [],
  );

  // Re-register completion provider when schemas or introspection change
  useEffect(() => {
    if (!editorRef.current || !isMonacoReady) return;

    const monaco = (window as unknown as { monaco?: typeof import("monaco-editor") }).monaco;
    if (!monaco || !monaco.languages) return;

    try {
      // Clean up previous provider
      if (completionDisposableRef.current) {
        completionDisposableRef.current.dispose();
      }

      // Register completion provider
      completionDisposableRef.current = monaco.languages.registerCompletionItemProvider("graphql", {
        triggerCharacters: ["{", "(", " ", "\n"],
        provideCompletionItems: (
          model: editor.ITextModel,
          position: Position,
        ): languages.ProviderResult<languages.CompletionList> => {
          const fullText = model.getValue();
          const offset = model.getOffsetAt(position);
          const textBeforeCursor = fullText.substring(0, offset);

          const word = model.getWordUntilPosition(position);
          const range = {
            startLineNumber: position.lineNumber,
            endLineNumber: position.lineNumber,
            startColumn: word.startColumn,
            endColumn: word.endColumn,
          };

          const suggestions: languages.CompletionItem[] = [];

          // ── Introspection-based completions (preferred) ──────────────
          if (introspectedSchema) {
            const operationCtx = detectOperationContext(textBeforeCursor);

            // Robust depth counting for both braces and parentheses
            let braceDepth = 0;
            let parenDepth = 0;
            for (const char of textBeforeCursor) {
              if (char === "{") braceDepth++;
              else if (char === "}") braceDepth--;
              if (char === "(") parenDepth++;
              else if (char === ")") parenDepth--;
            }

            // At the top level (depth 0) — suggest query/mutation keywords
            if (braceDepth === 0) {
              // Generic keyword fallbacks (always shown)
              suggestions.push(
                {
                  label: "query",
                  kind: monaco.languages.CompletionItemKind.Keyword,
                  insertText: "query {\n  $0\n}",
                  insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                  documentation: t("GRAPHQL_PLAYGROUND_PAGE.GRAPHQL_QUERY_BLOCK"),
                  detail: t("GRAPHQL_PLAYGROUND_PAGE.QUERY_KEYWORD"),
                  sortText: "9_query",
                  range,
                },
                {
                  label: "mutation",
                  kind: monaco.languages.CompletionItemKind.Keyword,
                  insertText: "mutation {\n  $0\n}",
                  insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                  documentation: t("GRAPHQL_PLAYGROUND_PAGE.GRAPHQL_MUTATION_BLOCK"),
                  detail: t("GRAPHQL_PLAYGROUND_PAGE.MUTATION_KEYWORD"),
                  sortText: "9_mutation",
                  range,
                },
              );

              // Full per-operation snippets (preferred — listed first via sortText)
              getFullQuerySnippets(introspectedSchema).forEach((s) => {
                suggestions.push(toMonacoItem(s, monaco, range));
              });
              getFullMutationSnippets(introspectedSchema).forEach((s) => {
                suggestions.push(toMonacoItem(s, monaco, range));
              });
            }

            // Depth 1 inside query/mutation — suggest operations
            if (braceDepth === 1 && operationCtx) {
              // Suggest operation names (getInventoryItems, etc.)
              const opSuggestions =
                operationCtx === "query"
                  ? getQuerySuggestions(introspectedSchema)
                  : getMutationSuggestions(introspectedSchema);

              opSuggestions.forEach((s) => {
                suggestions.push(toMonacoItem(s, monaco, range));
              });

              // Also suggest arguments when cursor is inside parentheses of an operation
              if (parenDepth > 0) {
                const matches = Array.from(textBeforeCursor.matchAll(/(\w+)\s*\(/g));
                const opMatch = matches.pop()?.[1];

                if (opMatch && operationCtx) {
                  const parentTypeName = operationCtx === "query" ? "Query" : "Mutation";
                  const argSuggestions = getArgumentSuggestions(
                    opMatch,
                    parentTypeName,
                    introspectedSchema,
                  );
                  argSuggestions.forEach((s: IntrospectionSuggestion) => {
                    suggestions.push(toMonacoItem(s, monaco, range));
                  });
                }
              }
            }

            // Depth >= 2 — inside a field selection or input block
            if (braceDepth >= 2) {
              const blockPath = resolveInputBlockPath(textBeforeCursor);
              const operationFieldName = detectCurrentFieldName(textBeforeCursor);
              const resolvedInputType =
                operationCtx && operationFieldName
                  ? resolveInputObjectTypeAtCursor({
                      schema: introspectedSchema,
                      operationContext: operationCtx,
                      operationFieldName,
                      blockPath,
                    })
                  : null;

              if (resolvedInputType) {
                const inputSuggestions = getInputFieldSuggestions(
                  resolvedInputType.name,
                  introspectedSchema,
                );
                inputSuggestions.forEach((s) => {
                  suggestions.push(toMonacoItem(s, monaco, range));
                });
              } else {
                // Inside a field selection set — try to detect the return type
                // Look for items { pattern or the parent operation
                const textForMatching = textBeforeCursor.replace(/\n/g, " ");

                // Check if inside items { } block
                const lastItemsIdx = textBeforeCursor.lastIndexOf("items");
                let isInsideItems = false;

                if (lastItemsIdx !== -1) {
                  const afterItems = textBeforeCursor.substring(lastItemsIdx);
                  const openBrace = afterItems.indexOf("{");
                  if (openBrace !== -1) {
                    let depth = 1;
                    const afterBrace = textBeforeCursor.substring(lastItemsIdx + openBrace + 1);
                    for (const char of afterBrace) {
                      if (char === "{") depth++;
                      else if (char === "}") depth--;
                      if (depth === 0) break;
                    }
                    isInsideItems = depth > 0;
                  }
                }

                // Detect the parent operation to find its return type
                const opMatch = textForMatching.match(/(\w+)\s*\(/)?.[1];

                if (opMatch && operationCtx) {
                  const parentType =
                    operationCtx === "query"
                      ? introspectedSchema.getQueryType()
                      : introspectedSchema.getMutationType();

                  if (parentType) {
                    const field = parentType.getFields()[opMatch];
                    if (field) {
                      let returnType = field.type;
                      // Unwrap NonNull/List
                      while (isNonNullType(returnType) || isListType(returnType)) {
                        returnType = (returnType as unknown as { ofType: typeof returnType })
                          .ofType;
                      }

                      if (isObjectType(returnType)) {
                        if (isInsideItems) {
                          // Inside items — suggest fields of the "items" sub-type
                          const itemsField = returnType.getFields()["items"];
                          if (itemsField) {
                            let itemType = itemsField.type;
                            while (isNonNullType(itemType) || isListType(itemType)) {
                              itemType = (itemType as unknown as { ofType: typeof itemType })
                                .ofType;
                            }
                            if (isObjectType(itemType)) {
                              const fieldSuggestions = getFieldSuggestions(
                                (itemType as { name: string }).name,
                                introspectedSchema,
                              );
                              fieldSuggestions.forEach((s) => {
                                suggestions.push(toMonacoItem(s, monaco, range));
                              });
                            }
                          }
                        } else {
                          // Directly inside the operation return type
                          const fieldSuggestions = getFieldSuggestions(
                            (returnType as { name: string }).name,
                            introspectedSchema,
                            { omitPaginationMirrorFields: true },
                          );
                          fieldSuggestions.forEach((s) => {
                            suggestions.push(toMonacoItem(s, monaco, range));
                          });
                        }
                      }
                    }
                  }
                }
              }
            }

            // If we got introspection suggestions, return them
            if (suggestions.length > 0) {
              return { suggestions };
            }
          }

          // ── Fallback: schema-list-based completions ─────────────────
          // Used when introspection is not available (e.g. gateway pod not running)

          // Detect if we're inside an input block or items block by analyzing brace nesting
          const lastInputIndex = textBeforeCursor.lastIndexOf("input: {");

          let isInsideInputBlock = false;
          let isInsideItemsBlock = false;

          // Check input block
          if (lastInputIndex !== -1) {
            const textAfterInput = textBeforeCursor.substring(lastInputIndex + 8);
            let braceDepth = 1;

            for (const char of textAfterInput) {
              if (char === "{") braceDepth++;
              else if (char === "}") braceDepth--;
              if (braceDepth === 0) {
                isInsideInputBlock = false;
                break;
              }
            }

            if (braceDepth > 0) {
              isInsideInputBlock = true;
            }
          }

          // Check items block
          const itemsPattern = textBeforeCursor.lastIndexOf("items");
          if (itemsPattern !== -1) {
            const afterItems = textBeforeCursor.substring(itemsPattern);
            const openBraceIndex = afterItems.indexOf("{");

            if (openBraceIndex !== -1) {
              const textAfterOpenBrace = textBeforeCursor.substring(
                itemsPattern + openBraceIndex + 1,
              );
              let braceDepth = 1;

              for (const char of textAfterOpenBrace) {
                if (char === "{") braceDepth++;
                else if (char === "}") braceDepth--;
                if (braceDepth === 0) {
                  isInsideItemsBlock = false;
                  break;
                }
              }

              if (braceDepth > 0) {
                isInsideItemsBlock = true;
              }
            }
          }

          // Try to detect which schema we're working with
          let currentSchemaName: string | null = null;
          const textForMatching = textBeforeCursor.replace(/\n/g, " ");

          // Typed `where` fallback completion. Follow the same recursive
          // entity/DTO contract exposed by GraphQL introspection so an
          // unavailable gateway does not reduce filters to top-level fields.
          const fallbackBlockPath = resolveInputBlockPath(textBeforeCursor);
          if (fallbackBlockPath[0] === "where") {
            const operationMatch = Array.from(
              textForMatching.matchAll(
                /(?:get|updateMany|update|deleteMany|delete)(\w+?)(?:s)?\s*\(/g,
              ),
            ).pop();
            const entityName = operationMatch?.[1];
            const entitySchema = schemas.find((s) => s.schemaName === entityName);
            const dtoByName = new Map(dtoSchemas.map((s) => [s.schemaName.trim(), s] as const));

            if (entitySchema) {
              let fields = entitySchema.fields;
              let leafType: string | null = null;
              const path = fallbackBlockPath
                .slice(1)
                .filter((part) => !LOGICAL_OPERATOR_FIELDS.has(part) && !/^\d+$/.test(part));

              for (const segment of path) {
                const field = fields.find((candidate) => candidate.name === segment);
                if (!field) {
                  fields = [];
                  leafType = null;
                  break;
                }

                const nestedFields =
                  field.fields && field.fields.length > 0
                    ? field.fields
                    : dtoByName.get(field.type.trim())?.fields;
                if (nestedFields && nestedFields.length > 0) {
                  fields = nestedFields;
                  leafType = null;
                } else {
                  fields = [];
                  leafType = field.type;
                }
              }

              const addFallback = (
                label: string,
                insertText: string,
                detail: string,
                kind: languages.CompletionItemKind,
              ) =>
                suggestions.push({
                  label,
                  kind,
                  insertText,
                  insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                  documentation: detail,
                  detail,
                  sortText: `0_${label}`,
                  range,
                });

              if (leafType) {
                // GeoJson is matched before the numeric/date fallback, which
                // would otherwise suggest gt/gte/lt/lte on a geometry — the
                // filter input has no such operators, so the suggestion
                // would only produce a query the server rejects.
                const operatorNames =
                  leafType === "String" || leafType === "ID"
                    ? ["eq", "neq", "contains", "startsWith", "endsWith", "in"]
                    : leafType === "Boolean"
                      ? ["eq", "neq"]
                      : leafType === "GeoJson"
                        ? ["eq", "neq", "near", "within", "intersects"]
                        : ["eq", "neq", "gt", "gte", "lt", "lte", "in"];
                // near/within/intersects take an input object rather than a
                // scalar, so they complete with that shape filled in.
                const polygonSnippet =
                  'geometry: { type: "Polygon", coordinates: [[[${1:0}, ${2:0}], [${3:0}, ${4:0}], [${5:0}, ${6:0}], [${1:0}, ${2:0}]]] }';
                const geoSnippets: Record<string, string> = {
                  near: 'near: { geometry: { type: "Point", coordinates: [${1:lon}, ${2:lat}] }, maxDistanceMeters: ${3:1000} }',
                  within: `within: { ${polygonSnippet} }`,
                  intersects: `intersects: { ${polygonSnippet} }`,
                };
                operatorNames.forEach((operator) =>
                  addFallback(
                    operator,
                    leafType === "GeoJson" && geoSnippets[operator]
                      ? geoSnippets[operator]
                      : operator === "in"
                        ? `${operator}: [\${1}]`
                        : `${operator}: \${1}`,
                    t("GRAPHQL_PLAYGROUND_PAGE.LEAFTYPE_FILTER_OPERATOR", { leafType }),
                    monaco.languages.CompletionItemKind.Keyword,
                  ),
                );
              } else {
                fields.forEach((field) => {
                  const nested =
                    (field.fields && field.fields.length > 0) ||
                    !!dtoByName.get(field.type.trim())?.fields.length;
                  addFallback(
                    field.name,
                    `${field.name}: {\n  \${1}\n}`,
                    nested
                      ? t("GRAPHQL_PLAYGROUND_PAGE.FILTER_FIELDS_INSIDE_TYPE", { type: field.type })
                      : t("GRAPHQL_PLAYGROUND_PAGE.FILTER_NAME_TYPE", {
                          name: field.name,
                          type: field.type,
                        }),
                    nested
                      ? monaco.languages.CompletionItemKind.Class
                      : monaco.languages.CompletionItemKind.Field,
                  );
                });
                if (path.length === 0) {
                  ["and", "or"].forEach((operator) =>
                    addFallback(
                      operator,
                      `${operator}: [{\n  \${1}\n}]`,
                      t("GRAPHQL_PLAYGROUND_PAGE.LOGICAL_OPERATOR_CONDITIONS", {
                        operator: operator.toUpperCase(),
                      }),
                      monaco.languages.CompletionItemKind.Keyword,
                    ),
                  );
                }
              }

              if (suggestions.length > 0) return { suggestions };
            }
          }

          const insertMatch = textForMatching.match(/insert(\w+)\s*\(/);
          const updateMatch = textForMatching.match(/update(\w+)\s*\(/);
          const getMatches = textForMatching.matchAll(/get(\w+?)s?\s*\(/g);
          const getMatchesArray = Array.from(getMatches);
          const getMatch =
            getMatchesArray.length > 0 ? getMatchesArray[getMatchesArray.length - 1] : null;

          if (insertMatch) {
            currentSchemaName = insertMatch[1];
          } else if (updateMatch) {
            currentSchemaName = updateMatch[1];
          } else if (getMatch) {
            currentSchemaName = getMatch[1];
          }

          // Helper to recursively format nested DTO fields
          const formatNestedDtoInsert = (obj: Record<string, unknown>): string => {
            const lines: string[] = [];

            Object.entries(obj).forEach(([key, value], index) => {
              if (Array.isArray(value) && value.length > 0 && typeof value[0] === "object") {
                lines.push(`${key}: [{`);
                const nestedLines = formatNestedDtoInsert(value[0] as Record<string, unknown>);
                if (nestedLines) {
                  nestedLines.split("\n").forEach((line) => {
                    lines.push(`\t${line}`);
                  });
                }
                lines.push(`}]`);
              } else if (typeof value === "object" && value !== null && !Array.isArray(value)) {
                lines.push(`${key}: {`);
                const nestedLines = formatNestedDtoInsert(value as Record<string, unknown>);
                if (nestedLines) {
                  nestedLines.split("\n").forEach((line) => {
                    lines.push(`\t${line}`);
                  });
                }
                lines.push(`}`);
              } else {
                lines.push(`${key}: \${${index + 1}}`);
              }
            });

            return lines.join("\n");
          };

          const formatNestedDtoSelection = (obj: Record<string, unknown>): string => {
            const lines: string[] = [];

            Object.entries(obj).forEach(([key, value]) => {
              if (Array.isArray(value) && value.length > 0 && typeof value[0] === "object") {
                lines.push(`${key} {`);
                const nestedLines = formatNestedDtoSelection(value[0] as Record<string, unknown>);
                if (nestedLines) {
                  nestedLines.split("\n").forEach((line) => {
                    lines.push(`\t${line}`);
                  });
                }
                lines.push(`}`);
              } else if (typeof value === "object" && value !== null && !Array.isArray(value)) {
                lines.push(`${key} {`);
                const nestedLines = formatNestedDtoSelection(value as Record<string, unknown>);
                if (nestedLines) {
                  nestedLines.split("\n").forEach((line) => {
                    lines.push(`\t${line}`);
                  });
                }
                lines.push(`}`);
              } else {
                lines.push(`${key}`);
              }
            });

            return lines.join("\n");
          };

          // Suggest fields for input blocks (mutations) or items blocks (queries)
          if ((isInsideInputBlock || isInsideItemsBlock) && currentSchemaName) {
            const currentSchema = schemas.find((s) => s.schemaName === currentSchemaName);

            if (currentSchema && currentSchema.fields) {
              currentSchema.fields.forEach((field) => {
                const fieldTypeName = field.type?.trim();
                const isDto = fieldTypeName && dtoPreviewMap.has(fieldTypeName);

                let insertText: string;
                let insertTextRules: languages.CompletionItemInsertTextRule | undefined;

                if (isDto) {
                  const nestedStructure = dtoPreviewMap.get(fieldTypeName);
                  if (nestedStructure) {
                    if (isInsideInputBlock) {
                      if (field.isArray) {
                        insertText = `${field.name}: [{\n${formatNestedDtoInsert(nestedStructure)}\n}]`;
                      } else {
                        insertText = `${field.name}: {\n${formatNestedDtoInsert(nestedStructure)}\n}`;
                      }
                      insertTextRules =
                        monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet;
                    } else {
                      insertText = `${field.name} {\n${formatNestedDtoSelection(nestedStructure)}\n}`;
                      insertTextRules =
                        monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet;
                    }
                  } else {
                    insertText = isInsideInputBlock ? `${field.name}: \${1}` : field.name;
                    insertTextRules = isInsideInputBlock
                      ? monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet
                      : undefined;
                  }
                } else {
                  insertText = isInsideInputBlock ? `${field.name}: \${1}` : field.name;
                  insertTextRules = isInsideInputBlock
                    ? monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet
                    : undefined;
                }

                suggestions.push({
                  label: field.name,
                  kind: isDto
                    ? monaco.languages.CompletionItemKind.Class
                    : monaco.languages.CompletionItemKind.Field,
                  insertText,
                  insertTextRules,
                  ...fieldSuggestionText(field, Boolean(isDto), t),
                  sortText: `0_${field.name}`,
                  range,
                });
              });

              return { suggestions };
            }
          }

          // Add basic GraphQL keywords
          suggestions.push(
            {
              label: "query",
              kind: monaco.languages.CompletionItemKind.Keyword,
              insertText: "query {\n  $0\n}",
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.GRAPHQL_QUERY_BLOCK"),
              detail: t("GRAPHQL_PLAYGROUND_PAGE.QUERY_KEYWORD"),
              range,
            },
            {
              label: "mutation",
              kind: monaco.languages.CompletionItemKind.Keyword,
              insertText: "mutation {\n  $0\n}",
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.GRAPHQL_MUTATION_BLOCK"),
              detail: t("GRAPHQL_PLAYGROUND_PAGE.MUTATION_KEYWORD"),
              range,
            },
          );

          // Add dynamic schema-based completions
          schemas.forEach((schema) => {
            const schemaName = schema.schemaName;
            const fields = generateFieldSnippet(schema);

            suggestions.push({
              label: `get${schemaName}s`,
              kind: monaco.languages.CompletionItemKind.Function,
              insertText: `get${schemaName}s(
  where: {}
  order: []
  paging: {
    pageNo: 1
    pageSize: 10
  }
) {
  totalCount
  totalPages
  hasNextPage
  hasPreviousPage
  items {
    ${fields}
  }
}`,
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.QUERY_SCHEMANAME_ENTITIES_WITH", {
                schemaName,
              }),
              detail: t("GRAPHQL_PLAYGROUND_PAGE.QUERY_SCHEMANAME", { schemaName }),
              sortText: `0_get${schemaName}s`,
              range,
            });

            suggestions.push({
              label: `insert${schemaName}`,
              kind: monaco.languages.CompletionItemKind.Function,
              insertText: `insert${schemaName}(
  input: {
    \${1}
  }
) {
  acknowledged
  totalImpactedData
  itemId
}`,
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.INSERT_NEW_SCHEMANAME_ENTRY", {
                schemaName,
              }),
              detail: t(GRAPHQL_PLAYGROUND_PAGE_MUTATION_SCHEMANAME, { schemaName }),
              sortText: `0_insert${schemaName}`,
              range,
            });

            suggestions.push({
              label: `update${schemaName}`,
              kind: monaco.languages.CompletionItemKind.Function,
              insertText: `update${schemaName}(
  where: {}
  input: {
    \${1}
  }
) {
  acknowledged
  totalImpactedData
  itemId
}`,
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.UPDATE_SCHEMANAME_ENTRY", { schemaName }),
              detail: t(GRAPHQL_PLAYGROUND_PAGE_MUTATION_SCHEMANAME, { schemaName }),
              sortText: `0_update${schemaName}`,
              range,
            });

            suggestions.push({
              label: `delete${schemaName}`,
              kind: monaco.languages.CompletionItemKind.Function,
              insertText: `delete${schemaName}(
  where: {}
) {
  acknowledged
  totalImpactedData
  itemId
}`,
              insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
              documentation: t("GRAPHQL_PLAYGROUND_PAGE.DELETE_SCHEMANAME_ENTRY", { schemaName }),
              detail: t(GRAPHQL_PLAYGROUND_PAGE_MUTATION_SCHEMANAME, { schemaName }),
              sortText: `0_delete${schemaName}`,
              range,
            });
          });

          return { suggestions };
        },
      });
    } catch (error) {
      console.error("Error registering completion provider:", error);
    }
  }, [
    schemas,
    generateFieldSnippet,
    isMonacoReady,
    dtoPreviewMap,
    dtoSchemas,
    introspectedSchema,
    toMonacoItem,
    t,
  ]);

  // Latest values for the Monaco handlers registered once per mount below. They are
  // updated after render, never during it, so the registrations need not be redone.
  const executeOperationRef = useRef(executeOperation);
  const parseOperationsRef = useRef(parseOperations);
  const tRef = useRef(t);
  useEffect(() => {
    executeOperationRef.current = executeOperation;
  }, [executeOperation]);
  useEffect(() => {
    parseOperationsRef.current = parseOperations;
  }, [parseOperations]);
  useEffect(() => {
    tRef.current = t;
  }, [t]);

  // Register the CodeLens "Run" command, the two shortcuts and the CodeLens provider once
  // per mount, through Monaco's public disposable APIs. Monaco's command and keybinding
  // services are shared by every editor and outlive this page, so everything registered
  // here is disposed on unmount; nothing patches the shared command service.
  useEffect(() => {
    if (!editorRef.current || !isMonacoReady) return;

    const monaco = (window as unknown as { monaco?: typeof import("monaco-editor") }).monaco;
    if (!monaco || !monaco.languages) return;

    const disposables: IDisposable[] = [];
    // Each registration is owned as soon as it returns, so a later throw disposes it too.
    const own = (disposable: IDisposable) => {
      disposables.push(disposable);
    };
    const disposeAll = () => disposables.forEach((disposable) => disposable.dispose());

    try {
      own(
        monaco.editor.registerCommand(
          RUN_OPERATION_COMMAND,
          (_accessor, operationText: unknown) => {
            if (typeof operationText !== "string") return;
            return executeOperationRef.current(operationText);
          },
        ),
      );
      own(
        monaco.editor.registerCommand(INSERT_NEWLINE_COMMAND, () =>
          // Shift+Enter inserts a newline without accepting any active suggestion
          editorRef.current?.trigger("keyboard", "type", { text: "\n" }),
        ),
      );
      own(
        monaco.editor.registerCommand(EXECUTE_COMMAND, () =>
          document.getElementById("graphql-execute-btn")?.click(),
        ),
      );
      own(
        monaco.editor.addKeybindingRule({
          keybinding: monaco.KeyMod.Shift | monaco.KeyCode.Enter,
          command: INSERT_NEWLINE_COMMAND,
          when: QUERY_EDITOR_CONTEXT_KEY,
        }),
      );
      own(
        monaco.editor.addKeybindingRule({
          keybinding: monaco.KeyMod.CtrlCmd | monaco.KeyMod.Shift | monaco.KeyCode.KeyE,
          command: EXECUTE_COMMAND,
          when: QUERY_EDITOR_CONTEXT_KEY,
        }),
      );
      own(
        monaco.languages.registerCodeLensProvider("graphql", {
          provideCodeLenses: (model) => {
            const translate = tRef.current;
            const unnamed = translate("GRAPHQL_PLAYGROUND_PAGE.UNNAMED");
            const lenses = parseOperationsRef.current(model.getValue()).map((op) => ({
              range: {
                startLineNumber: op.startLine,
                startColumn: 1,
                endLineNumber: op.startLine,
                endColumn: 1,
              },
              command: {
                id: RUN_OPERATION_COMMAND,
                title:
                  op.name === unnamed
                    ? translate("GRAPHQL_PLAYGROUND_PAGE.RUN_TYPE", { type: op.type })
                    : translate("GRAPHQL_PLAYGROUND_PAGE.RUN_TYPE_NAME", {
                        type: op.type,
                        name: op.name,
                      }),
                // The lens carries its own operation text, so a click never reads stale state.
                arguments: [op.text],
              },
            }));

            return { lenses, dispose: () => {} };
          },
          resolveCodeLens: (_model, codeLens) => codeLens,
        }),
      );
    } catch (error) {
      console.error("Error registering CodeLens provider:", error);
      disposeAll();
      return;
    }

    return disposeAll;
  }, [isMonacoReady]);

  // Cleanup on unmount
  useEffect(() => {
    return () => {
      if (completionDisposableRef.current) {
        completionDisposableRef.current.dispose();
      }
    };
  }, []);

  const handleExecuteQuery = async () => {
    // Parse all operations in the editor
    const operations = parseOperations(query);

    // If no operations found, try to execute the entire query as-is
    if (operations.length === 0) {
      try {
        // Inject mock-data tag for insert operations
        const modifiedQuery = injectMockDataTag(query);

        const data = await executeGraphQL({
          projectShortKey,
          query: modifiedQuery,
        });
        const newTab: ResponseTab = {
          id: `response-${Date.now()}`,
          name: t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE),
          content: JSON.stringify(data, null, 2),
        };
        setResponses([newTab]);
        setActiveResponseTab(newTab.id);
      } catch (error) {
        const newTab: ResponseTab = {
          id: `response-${Date.now()}`,
          name: t("GRAPHQL_PLAYGROUND_PAGE.ERROR"),
          content: JSON.stringify({ error: String(error) }, null, 2),
        };
        setResponses([newTab]);
        setActiveResponseTab(newTab.id);
      }
      return;
    }

    // Execute all operations one by one
    const newResponses: ResponseTab[] = [];
    for (let i = 0; i < operations.length; i++) {
      const operation = operations[i];

      try {
        // Inject mock-data tag for insert operations
        const modifiedQuery = injectMockDataTag(operation.text);

        const data = await executeGraphQL({
          projectShortKey,
          query: modifiedQuery,
        });

        newResponses.push({
          id: `response-${i}`,
          name:
            operations.length === 1
              ? t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE)
              : t("GRAPHQL_PLAYGROUND_PAGE.RESPONSE_VALUE", { value: i + 1 }),
          content: JSON.stringify(data, null, 2),
        });
      } catch (error) {
        newResponses.push({
          id: `response-${i}`,
          name:
            operations.length === 1
              ? t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE)
              : t("GRAPHQL_PLAYGROUND_PAGE.RESPONSE_VALUE", { value: i + 1 }),
          content: JSON.stringify({ error: String(error) }, null, 2),
        });
      }
    }

    setResponses(newResponses);
    // Set active tab to the first response
    if (newResponses.length > 0) {
      setActiveResponseTab(newResponses[0].id);
    }
  };

  // With at most one response, the panel shows it, or the empty state when there is none yet.
  const firstResponse: ResponseTab | undefined = responses[0];

  return (
    <>
      {/* Stacked on phones, with a gap so Response reads as its own panel
            rather than running straight on from the editor's empty space. */}
      <div className="relative flex flex-1 flex-col gap-4 overflow-hidden md:flex-row md:gap-0">
        {/* Query Editor panel */}
        <div className="flex min-h-[320px] w-full flex-col border-b border-border/40 md:min-h-0 md:w-1/2 md:border-b-0 md:border-r">
          <div className="flex h-10 shrink-0 items-center justify-between border-b border-border/40 bg-muted/10 px-4">
            <div className="flex items-center gap-2">
              <span className="text-xs font-medium text-muted-foreground">
                {t("GRAPHQL_PLAYGROUND_PAGE.QUERY_EDITOR")}
              </span>
              <div className="group relative">
                <Keyboard className="h-3.5 w-3.5 cursor-help text-muted-foreground/60 transition-colors hover:text-muted-foreground" />
                <div className="absolute left-0 top-full z-50 mt-2 hidden w-60 rounded-sm border border-border/40 bg-card p-3 text-xs shadow-xl group-hover:block">
                  <p className="mb-2 text-[11px] font-semibold uppercase tracking-widest text-muted-foreground">
                    {t("GRAPHQL_PLAYGROUND_PAGE.SHORTCUTS")}
                  </p>
                  <div className="space-y-1.5 text-muted-foreground">
                    <div className="flex items-center justify-between">
                      <span>{t("GRAPHQL_PLAYGROUND_PAGE.EXECUTE")}</span>
                      {/* eslint-disable-next-line no-restricted-syntax -- keyboard key names, shown as on the keyboard */}
                      <kbd className="rounded bg-muted/60 px-1.5 py-0.5 font-mono text-[10px] text-muted-foreground">
                        Ctrl+Shift+E
                      </kbd>
                    </div>
                    <div className="flex items-center justify-between">
                      <span>{t("GRAPHQL_PLAYGROUND_PAGE.NEW_LINE")}</span>
                      {/* eslint-disable-next-line no-restricted-syntax -- keyboard key names, shown as on the keyboard */}
                      <kbd className="rounded bg-muted/60 px-1.5 py-0.5 font-mono text-[10px] text-muted-foreground">
                        Shift+Enter
                      </kbd>
                    </div>
                    <div className="flex items-center justify-between">
                      <span>{t("GRAPHQL_PLAYGROUND_PAGE.NAVIGATE")}</span>
                      {/* eslint-disable-next-line no-restricted-syntax -- keyboard key names, shown as on the keyboard */}
                      <kbd className="rounded bg-muted/60 px-1.5 py-0.5 font-mono text-[10px] text-muted-foreground">
                        Tab
                      </kbd>
                    </div>
                  </div>
                </div>
              </div>
            </div>
            <Button
              id="graphql-execute-btn"
              size="sm"
              onClick={handleExecuteQuery}
              disabled={isLoading}
              className="h-7 gap-1.5 px-3 text-xs shadow-[0_0_12px_-2px_rgba(99,102,241,0.35)] hover:shadow-[0_0_16px_-2px_rgba(99,102,241,0.5)]"
            >
              <Play className="h-3 w-3" />
              {isLoading
                ? t("GRAPHQL_PLAYGROUND_PAGE.EXECUTING")
                : t("GRAPHQL_PLAYGROUND_PAGE.EXECUTE")}
            </Button>
          </div>
          <div className="flex-1 overflow-hidden">
            <GraphqlMonacoEditor
              height="100%"
              language="graphql"
              theme={monacoTheme}
              value={query}
              onChange={(value) => setQuery(value || "")}
              onMount={handleEditorDidMount}
              options={{
                minimap: { enabled: false },
                fontSize: 13,
                lineNumbers: "on",
                scrollBeyondLastLine: false,
                automaticLayout: true,
                tabSize: 2,
                wordWrap: "on",
                folding: true,
                formatOnPaste: true,
                formatOnType: true,
                codeLens: true,
              }}
            />
          </div>
        </div>

        {/* Response panel */}
        <div className="flex min-h-[280px] w-full flex-col border-t border-border/40 md:min-h-0 md:w-1/2 md:border-t-0">
          {responses.length > 1 ? (
            <Tabs
              value={activeResponseTab}
              onValueChange={setActiveResponseTab}
              className="flex h-full flex-col"
            >
              <div className="flex h-10 shrink-0 items-center border-b border-border/40 px-4">
                <TabsList className="h-full gap-4 self-stretch rounded-none border-0 bg-transparent p-0">
                  {responses.map((response) => (
                    <TabsTrigger
                      key={response.id}
                      value={response.id}
                      className="h-full rounded-none border-b-2 border-transparent px-0.5 text-xs font-medium text-muted-foreground shadow-none hover:text-foreground data-[state=active]:border-primary data-[state=active]:bg-transparent data-[state=active]:text-primary data-[state=active]:shadow-none"
                    >
                      {response.name}
                    </TabsTrigger>
                  ))}
                </TabsList>
              </div>
              {responses.map((response) => (
                <TabsContent
                  key={response.id}
                  value={response.id}
                  className="mt-0 flex-1 overflow-hidden"
                >
                  <GraphqlMonacoEditor
                    height="100%"
                    language="json"
                    theme={monacoTheme}
                    value={response.content}
                    options={{
                      readOnly: true,
                      minimap: { enabled: false },
                      fontSize: 13,
                      lineNumbers: "on",
                      scrollBeyondLastLine: false,
                      automaticLayout: true,
                      tabSize: 2,
                      wordWrap: "on",
                      folding: true,
                      codeLens: false,
                    }}
                  />
                </TabsContent>
              ))}
            </Tabs>
          ) : (
            <>
              <div className="flex h-10 shrink-0 items-center border-b border-border/40 bg-muted/10 px-4">
                <span className="text-xs font-medium text-muted-foreground">
                  {firstResponse?.name ?? t(GRAPHQL_PLAYGROUND_PAGE_RESPONSE)}
                </span>
              </div>
              <div className="flex-1 overflow-hidden">
                <GraphqlMonacoEditor
                  height="100%"
                  language="json"
                  theme={monacoTheme}
                  value={
                    firstResponse?.content ??
                    t("GRAPHQL_PLAYGROUND_PAGE.EXECUTE_A_QUERY_TO_SEE_THE_RESPONSE")
                  }
                  options={{
                    readOnly: true,
                    minimap: { enabled: false },
                    fontSize: 13,
                    lineNumbers: "on",
                    scrollBeyondLastLine: false,
                    automaticLayout: true,
                    tabSize: 2,
                    wordWrap: "on",
                    folding: true,
                    codeLens: false,
                  }}
                />
              </div>
            </>
          )}
        </div>
      </div>

      {/* Schemas Introspection Drawer */}
      <SchemasDrawer
        open={isSchemasDrawerOpen}
        onOpenChange={setIsSchemasDrawerOpen}
        data={schemasIntrospectionData}
        isLoading={isSchemasDrawerLoading}
        onUseQuery={handleUseQueryFromSchemas}
      />
    </>
  );
};
