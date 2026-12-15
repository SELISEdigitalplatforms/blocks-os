import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS } from "@/modules/logic/function-app/constants/function-app.constant";

export interface IDeployedFunctionRoute {
  method: string;
  path: string;
}

export interface IDeployedFunctionAccess {
  roles: string[];
  permissions: string[];
  roleMatch: string;
  permissionMatch: string;
  combine: string;
  /** The IAM permission the Blocks protected-endpoint check needs (then the lists are empty). */
  resource?: string | null;
}

/** A function of the live (deployed) version, as `GET functionapp/functions` returns it. */
export interface IDeployedFunction {
  id: string;
  name: string;
  visibility: "public" | "signed-in" | "private";
  triggers: string[];
  routes: IDeployedFunctionRoute[];
  access: IDeployedFunctionAccess | null;
  needsSignedInCaller: boolean;
  hasAccessRules: boolean;
  canBeCalledOverHttp: boolean;
}

export interface IDeployedFunctions {
  commitId: string | null;
  functions: IDeployedFunction[];
}

/** The picker, the route list, the warnings and the canvas badge ask at nearly the same moment; one request serves them. */
const SHARED_FETCH_MS = 5000;
let sharedFetch: { at: number; promise: Promise<IDeployedFunction[]> } | null = null;

/** The deployed functions of the project (empty when nothing is deployed). Errors reject; callers decide what to show. */
export const loadDeployedFunctions = (): Promise<IDeployedFunction[]> => {
  const now = Date.now();
  if (sharedFetch && now - sharedFetch.at < SHARED_FETCH_MS) return sharedFetch.promise;
  const promise = api.logic
    .get<IDeployedFunctions>(FUNCTION_APP_ENDPOINTS.FUNCTIONS)
    .then((res) => res?.functions ?? []);
  sharedFetch = { at: now, promise };
  promise.catch(() => {
    sharedFetch = null;
  });
  return promise;
};

/** Test hook: forget the shared request. */
export const resetDeployedFunctionsCache = () => {
  sharedFetch = null;
};
