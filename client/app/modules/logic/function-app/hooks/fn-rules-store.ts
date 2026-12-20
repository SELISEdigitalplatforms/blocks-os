import { create } from "zustand";
import { FALLBACK_RULES, FALLBACK_SDK_TYPES } from "@/modules/logic/function-app/constants/fn-rules-fallback";
import type { FnRulesSource, IFnRules, ISdkTypes } from "@/modules/logic/function-app/types/fn-rules.types";

interface IFnRulesState {
  /** The rules in use: the service's once loaded, the built-in default before that or when it cannot be reached. */
  rules: IFnRules;
  rulesSource: FnRulesSource;
  sdkTypes: ISdkTypes;
  sdkSource: FnRulesSource;
  /** Example cases of the service that the console's own checks answer differently (the editor is out of date). */
  mismatches: string[];
  /** SDK members the Guide's ctx reference does not explain yet (the Guide is out of date). */
  guideGaps: string[];
  setRules: (rules: IFnRules, source: FnRulesSource, mismatches: string[]) => void;
  setSdkTypes: (sdkTypes: ISdkTypes, source: FnRulesSource, guideGaps: string[]) => void;
}

/** The Function BE's rules and SDK types for this session (filled by `useFnRulesSync`). */
export const useFnRulesStore = create<IFnRulesState>((set) => ({
  rules: FALLBACK_RULES,
  rulesSource: "loading",
  sdkTypes: FALLBACK_SDK_TYPES,
  sdkSource: "loading",
  mismatches: [],
  guideGaps: [],
  setRules: (rules, rulesSource, mismatches) => set({ rules, rulesSource, mismatches }),
  setSdkTypes: (sdkTypes, sdkSource, guideGaps) => set({ sdkTypes, sdkSource, guideGaps }),
}));

/** The rules in use now (for plain functions; components use `useFnRules` so they update when the rules arrive). */
export const fnRules = (): IFnRules => useFnRulesStore.getState().rules;

/** The rules in use, as a hook (re-renders when the service's rules replace the built-in ones). */
export const useFnRules = (): IFnRules => useFnRulesStore((state) => state.rules);

/** True for an import specifier or a dependency name the build refuses. */
export const isBlockedModule = (name: string, rules: IFnRules = fnRules()) => rules.blockedModules.some((item) => item.name === name);

/** lib/ depth is an OS workspace rule (server WorkspacePathRules); the build sets no lib/ limit. */
const LIB_MAX_SUB_FOLDERS = 4;

/** Sub-folders allowed under a workspace root: the build's limit for functions/ and middleware/, the OS limit for lib/. */
export const maxSubFoldersOf = (root: string, rules: IFnRules = fnRules()) => (root.startsWith("lib/") ? LIB_MAX_SUB_FOLDERS : rules.workspace.maxSubFolders);
