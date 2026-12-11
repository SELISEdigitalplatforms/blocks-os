import type { ActionTarget, IAction } from "../models/actions.model";

/** Prefix of the actions a function declares; blocks-functions sends them (not Genesis). */
export const FUNCTION_ACTION_PREFIX = "fn.";

/**
 * The switches blocks-functions honours for a function action (`fn.*`): its relay sends the action only to these
 * targets. A switch outside this set would do nothing, so the page does not offer it.
 */
export const FUNCTION_ACTION_TARGETS: ReadonlySet<ActionTarget> = new Set<ActionTarget>(["workflow"]);

/** Whether turning this switch on can have an effect. Blocks actions (sent by Genesis) support every target. */
export const isTargetSupported = (action: IAction, target: ActionTarget): boolean =>
  !action.name.startsWith(FUNCTION_ACTION_PREFIX) || FUNCTION_ACTION_TARGETS.has(target);
