/**
 * The rules the Function BE builds with (`GET /api/fn/manage/rules`, blocks-functions contracts `functionRulesSchema`).
 * The console checks code and settings with these values; it keeps no copy of its own (a small built-in default is
 * used only while the service cannot be reached).
 */

/** A regex source string (`new RegExp(pattern)`) and the text that explains it. */
export interface IFnPattern {
  pattern: string;
  message: string;
}

export interface IMiddlewareMatchRule {
  functions?: { include?: string[]; exclude?: string[] };
  tags?: { any?: string[]; all?: string[]; none?: string[] };
}

/** One example of the middleware match rule: whether the middleware runs for the function. */
export interface IMiddlewareMatchCase {
  name: string;
  middleware: { name: string; match?: IMiddlewareMatchRule };
  fn: { id: string; name: string; tags?: string[]; skipMiddleware?: string[] };
  runs: boolean;
}

/** One example of the route path rules: whether the build accepts the path. */
export interface IRoutePathCase {
  path: string;
  valid: boolean;
}

export interface IFnRules {
  /** Changes whenever a value changes ("built-in" for the default). */
  version: string;
  functionId: IFnPattern;
  label: IFnPattern;
  /** Not allowed as a function id or as the first part of a route. */
  reservedNames: string[];
  routes: { pathPattern: string; paramNamePattern: string; literalPattern: string; maxRoutes: number; methods: string[] };
  triggers: string[];
  functionLimits: {
    maxFunctions: number;
    maxNameLength: number;
    maxBodyLimitBytes: number;
    maxRateLimitPerMinute: number;
    maxSchedules: number;
    maxCronLength: number;
    maxSchedulePayloadBytes: number;
  };
  workspace: {
    maxFiles: number;
    maxFileBytes: number;
    maxTotalBytes: number;
    maxPathLength: number;
    maxSegmentLength: number;
    /** Sub-folders under functions/ and middleware/ (functions/a/b/c/x.ts = 3). */
    maxSubFolders: number;
    maxLockfileBytes: number;
  };
  middleware: { maxMiddleware: number; maxChain: number; maxTags: number; maxListItems: number };
  earlyScan: { maxFiles: number; maxCodeBytes: number; maxPackages: number };
  actions: {
    namePattern: string;
    fieldNamePattern: string;
    fieldTypes: string[];
    maxActions: number;
    maxNameLength: number;
    maxLabelLength: number;
    maxFields: number;
  };
  /** Every refused import name (plain and `node:<name>`), with the reason. */
  blockedModules: { name: string; message: string }[];
  /** Examples of the rules that are code; the console checks its own code against them. */
  cases: { middlewareMatch: IMiddlewareMatchCase[]; routePaths: IRoutePathCase[] };
}

/** `GET /api/fn/manage/sdk-types`: the SDK declaration files the build type checks with, by file name. */
export interface ISdkTypes {
  version: string;
  files: Record<string, string>;
}

/** Where the values in use come from. */
export type FnRulesSource = "loading" | "service" | "built-in";
