/** Headers the platform's gateway and runtime add (server software, routing, internal timings); never shown. */
const PLATFORM_HEADERS = new Set(["server", "via", "x-envoy-upstream-service-time"]);
const PLATFORM_PREFIXES = ["x-envoy-", "x-fn-"];

const isPlatformHeader = (name: string) => {
  const lower = name.toLowerCase();
  return PLATFORM_HEADERS.has(lower) || PLATFORM_PREFIXES.some((prefix) => lower.startsWith(prefix));
};

/** The answer's headers as the user sees them: the function's own headers, without the platform's. */
export const answerHeaders = (response: Response): Record<string, string> => {
  const headers: Record<string, string> = {};
  response.headers.forEach((value, name) => {
    if (!isPlatformHeader(name)) headers[name] = value;
  });
  return headers;
};
