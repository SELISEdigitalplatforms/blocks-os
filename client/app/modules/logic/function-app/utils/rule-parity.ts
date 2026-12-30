import { routeProblemOf } from "@/modules/logic/function-app/components/settings-editor/model/function-settings";
import type { IFnRules, IMiddlewareMatchCase } from "@/modules/logic/function-app/types/fn-rules.types";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { runsFor } from "@/modules/logic/function-app/utils/middleware-match";

const entriesOf = (item: IMiddlewareMatchCase): [IMiddlewareEntry, IFunctionEntry] => [
  { name: item.middleware.name, order: 0, phases: ["before"], match: item.middleware.match },
  { id: item.fn.id, name: item.fn.name, visibility: "public", triggers: ["http"], routes: [], tags: item.fn.tags ?? [], skipMiddleware: item.fn.skipMiddleware ?? [] },
];

/**
 * The service's example cases (`cases` of `GET /manage/rules`) that the console's own code answers differently: the
 * middleware matcher and the route check. Empty = the editor agrees with the service that builds the code.
 */
export const ruleMismatches = (rules: IFnRules): string[] => [
  ...rules.cases.middlewareMatch.filter((item) => runsFor(...entriesOf(item)) !== item.runs).map((item) => `middleware: ${item.name}`),
  ...rules.cases.routePaths.filter((item) => (routeProblemOf(item.path, rules) === null) !== item.valid).map((item) => `route: ${item.path}`),
];
