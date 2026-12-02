/** "Copy as code": one call as curl, fetch, axios, C# HttpClient or Python requests. */

export const SNIPPET_LANGUAGES = ["curl", "fetch", "axios", "csharp", "python"] as const;
export type SnippetLanguage = (typeof SNIPPET_LANGUAGES)[number];

/** What the snippet shows; the token is already replaced by a placeholder unless the user asked for it. */
export interface ISnippetInput {
  method: string;
  /** Full address, with the query. */
  url: string;
  /** Every header, `x-blocks-key` included. */
  headers: Record<string, string>;
  /** Text body (JSON, text, url-encoded). */
  body?: string;
  /** Form data fields; a file is `{ file: name }`. */
  form?: { name: string; value: string; file?: string }[];
}

export const TOKEN_PLACEHOLDER = "{{token}}";

/** The headers with the Authorization value replaced by `Bearer {{token}}` (the real token stays out of the code). */
export const hideToken = (headers: Readonly<Record<string, string>>): Record<string, string> =>
  Object.fromEntries(Object.entries(headers).map(([name, value]) => [name, name.toLowerCase() === "authorization" ? `Bearer ${TOKEN_PLACEHOLDER}` : value]));

const SHELL_QUOTE = String.raw`'\''`;
const CS_QUOTE = String.raw`\"`;
const CS_NEWLINE = String.raw`\n`;
const CONTENT_TYPE = "content-type";
const quoteShell = (text: string) => "'" + text.replaceAll("'", SHELL_QUOTE) + "'";
const quoteJs = (text: string) => JSON.stringify(text);
const quoteCs = (text: string) => '"' + text.replaceAll("\\", "\\\\").replaceAll('"', CS_QUOTE).replaceAll("\n", CS_NEWLINE) + '"';
const quotePy = (text: string) => JSON.stringify(text);

const withoutContentTypeForForm = (input: ISnippetInput) =>
  input.form ? Object.entries(input.headers).filter(([name]) => name.toLowerCase() !== CONTENT_TYPE) : Object.entries(input.headers);

const curl = (input: ISnippetInput) => {
  const lines = [`curl -X ${input.method} ${quoteShell(input.url)}`];
  withoutContentTypeForForm(input).forEach(([name, value]) => lines.push("  -H " + quoteShell(name + ": " + value)));
  input.form?.forEach((field) => lines.push("  -F " + quoteShell(field.file ? field.name + "=@" + field.file : field.name + "=" + field.value)));
  if (input.body !== undefined) lines.push(`  --data-raw ${quoteShell(input.body)}`);
  return lines.join(" \\\n");
};

const jsForm = (input: ISnippetInput) =>
  input.form
    ? [
        "const form = new FormData();",
        ...input.form.map((field) => (field.file ? `form.append(${quoteJs(field.name)}, fileInput.files[0]); // ${field.file}` : `form.append(${quoteJs(field.name)}, ${quoteJs(field.value)});`)),
        "",
      ]
    : [];

const jsBody = (input: ISnippetInput) => {
  if (input.form) return "form";
  return input.body === undefined ? undefined : quoteJs(input.body);
};

const fetchCode = (input: ISnippetInput) => {
  const headers = Object.fromEntries(withoutContentTypeForForm(input));
  const body = jsBody(input);
  return [
    ...jsForm(input),
    `const response = await fetch(${quoteJs(input.url)}, {`,
    `  method: ${quoteJs(input.method)},`,
    `  headers: ${JSON.stringify(headers, null, 2).replaceAll("\n", "\n  ")},`,
    ...(body === undefined ? [] : [`  body: ${body},`]),
    "});",
    "const data = await response.text();",
  ].join("\n");
};

const axiosCode = (input: ISnippetInput) => {
  const headers = Object.fromEntries(withoutContentTypeForForm(input));
  const body = jsBody(input);
  return [
    'import axios from "axios";',
    "",
    ...jsForm(input),
    "const response = await axios.request({",
    `  method: ${quoteJs(input.method.toLowerCase())},`,
    `  url: ${quoteJs(input.url)},`,
    `  headers: ${JSON.stringify(headers, null, 2).replaceAll("\n", "\n  ")},`,
    ...(body === undefined ? [] : [`  data: ${body},`]),
    "});",
  ].join("\n");
};

const contentTypeOf = (headers: Readonly<Record<string, string>>) =>
  Object.entries(headers).find(([name]) => name.toLowerCase() === CONTENT_TYPE)?.[1] ?? "text/plain";

const csharpBody = (input: ISnippetInput) => {
  if (input.form) {
    return [
      "var form = new MultipartFormDataContent();",
      ...input.form.map((field) =>
        field.file
          ? `form.Add(new StreamContent(File.OpenRead(${quoteCs(field.file)})), ${quoteCs(field.name)}, ${quoteCs(field.file)});`
          : `form.Add(new StringContent(${quoteCs(field.value)}), ${quoteCs(field.name)});`,
      ),
      "request.Content = form;",
    ];
  }
  if (input.body === undefined) return [];
  const type = contentTypeOf(input.headers).split(";")[0];
  return [`request.Content = new StringContent(${quoteCs(input.body)}, Encoding.UTF8, ${quoteCs(type)});`];
};

const csharpCode = (input: ISnippetInput) =>
  [
    "using var client = new HttpClient();",
    `using var request = new HttpRequestMessage(new HttpMethod(${quoteCs(input.method)}), ${quoteCs(input.url)});`,
    ...Object.entries(input.headers)
      .filter(([name]) => name.toLowerCase() !== CONTENT_TYPE)
      .map(([name, value]) => `request.Headers.TryAddWithoutValidation(${quoteCs(name)}, ${quoteCs(value)});`),
    ...csharpBody(input),
    "using var response = await client.SendAsync(request);",
    "var text = await response.Content.ReadAsStringAsync();",
  ].join("\n");

const pythonBody = (input: ISnippetInput) => {
  if (input.form) {
    const data = input.form.filter((field) => !field.file).map((field) => `${quotePy(field.name)}: ${quotePy(field.value)}`);
    const files = input.form.filter((field) => field.file).map((field) => `${quotePy(field.name)}: open(${quotePy(field.file ?? "")}, "rb")`);
    return [`    data={${data.join(", ")}},`, ...(files.length ? [`    files={${files.join(", ")}},`] : [])];
  }
  return input.body === undefined ? [] : [`    data=${quotePy(input.body)}.encode("utf-8"),`];
};

const pythonCode = (input: ISnippetInput) =>
  [
    "import requests",
    "",
    "response = requests.request(",
    `    ${quotePy(input.method)},`,
    `    ${quotePy(input.url)},`,
    `    headers=${JSON.stringify(Object.fromEntries(withoutContentTypeForForm(input)))},`,
    ...pythonBody(input),
    ")",
    "print(response.status_code, response.text)",
  ].join("\n");

const WRITERS: Record<SnippetLanguage, (input: ISnippetInput) => string> = {
  curl,
  fetch: fetchCode,
  axios: axiosCode,
  csharp: csharpCode,
  python: pythonCode,
};

export const snippetFor = (language: SnippetLanguage, input: ISnippetInput) => WRITERS[language](input);
