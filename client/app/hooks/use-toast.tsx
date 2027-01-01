import * as React from "react";
import { ToastAction, type ToastActionElement, type ToastProps } from "@/components/ui-kits/toaster/toast";
import { isBillingRefusal, openSubscriptionUsage } from "@/lib/billing-refusal";
import { handleErrorMessages, getFeatureAccessDeniedMessage, isErrorWithErrors } from "@/lib/error";
import { isFeatureAccessDenied } from "@/lib/feature-access/access-denied";
import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.shared";
const TOAST_LIMIT = 1;
const TOAST_REMOVE_DELAY = 1000000;
/** A plan refusal has a reason to read and a button to reach, so it stays longer than the default 5 seconds. */
const BILLING_REFUSAL_TOAST_MS = 15_000;
type ToasterToast = ToastProps & {
  id: string;
  title?: React.ReactNode;
  description?: React.ReactNode;
  action?: ToastActionElement;
};
// Only ever consumed via `typeof` to build ActionType, never read at runtime, so it is
// declared as a type rather than a const object.
type ActionTypes = {
  ADD_TOAST: "ADD_TOAST";
  UPDATE_TOAST: "UPDATE_TOAST";
  DISMISS_TOAST: "DISMISS_TOAST";
  REMOVE_TOAST: "REMOVE_TOAST";
};
let count = 0;
function genId() {
  count = (count + 1) % Number.MAX_SAFE_INTEGER;
  return count.toString();
}
type ActionType = ActionTypes;
type Action =
  | {
      type: ActionType["ADD_TOAST"];
      toast: ToasterToast;
    }
  | {
      type: ActionType["UPDATE_TOAST"];
      toast: Partial<ToasterToast>;
    }
  | {
      type: ActionType["DISMISS_TOAST"];
      toastId?: ToasterToast["id"];
    }
  | {
      type: ActionType["REMOVE_TOAST"];
      toastId?: ToasterToast["id"];
    };
interface State {
  toasts: ToasterToast[];
}
const toastTimeouts = new Map<string, ReturnType<typeof setTimeout>>();
const addToRemoveQueue = (toastId: string) => {
  if (toastTimeouts.has(toastId)) {
    return;
  }
  const timeout = setTimeout(() => {
    toastTimeouts.delete(toastId);
    dispatch({
      type: "REMOVE_TOAST",
      toastId: toastId,
    });
  }, TOAST_REMOVE_DELAY);
  toastTimeouts.set(toastId, timeout);
};
export const reducer = (state: State, action: Action): State => {
  switch (action.type) {
    case "ADD_TOAST":
      return {
        ...state,
        toasts: [action.toast, ...state.toasts].slice(0, TOAST_LIMIT),
      };
    case "UPDATE_TOAST":
      return {
        ...state,
        toasts: state.toasts.map((t) => (t.id === action.toast.id ? { ...t, ...action.toast } : t)),
      };
    case "DISMISS_TOAST": {
      const { toastId } = action;
      if (toastId) {
        addToRemoveQueue(toastId);
      } else {
        state.toasts.forEach((toast) => {
          addToRemoveQueue(toast.id);
        });
      }
      return {
        ...state,
        toasts: state.toasts.map((t) =>
          t.id === toastId || toastId === undefined
            ? {
                ...t,
                open: false,
              }
            : t,
        ),
      };
    }
    case "REMOVE_TOAST":
      if (action.toastId === undefined) {
        return {
          ...state,
          toasts: [],
        };
      }
      return {
        ...state,
        toasts: state.toasts.filter((t) => t.id !== action.toastId),
      };
  }
};
const listeners: Array<(state: State) => void> = [];
let memoryState: State = { toasts: [] };
function dispatch(action: Action) {
  memoryState = reducer(memoryState, action);
  listeners.forEach((listener) => {
    listener(memoryState);
  });
}
type Toast = Omit<ToasterToast, "id">;
function toast({ ...props }: Toast) {
  const id = genId();
  const update = (props: ToasterToast) =>
    dispatch({
      type: "UPDATE_TOAST",
      toast: { ...props, id },
    });
  const dismiss = () => dispatch({ type: "DISMISS_TOAST", toastId: id });
  dispatch({
    type: "ADD_TOAST",
    toast: {
      ...props,
      id,
      open: true,
      onOpenChange: (open) => {
        if (!open) dismiss();
      },
    },
  });
  return {
    id: id,
    dismiss,
    update,
  };
}
type SuccessToastOptions = {
  title?: string;
  description: string;
};
type InfoToastOptions = {
  title?: string;
  description: string;
};
type ErrorToastOptions = {
  title?: string;
  errors: unknown;
  customMessages?: Record<string, string>;
};
export const showSuccessToast = ({ title, description }: SuccessToastOptions) => {
  toast({
    variant: "success",
    title: title ?? tStatic(I18N_MODULE, "common:SUCCESS"),
    description,
  });
};
export const showInfoToast = ({ title, description }: InfoToastOptions) => {
  toast({
    variant: "info",
    title: title ?? tStatic(I18N_MODULE, "USE_TOAST.INFO"),
    description,
  });
};
const ACCESS_DENIED_TOAST_GAP_MS = 3000;
let lastAccessDeniedToast = 0;

/**
 * "You don't have access to do this in this environment. Ask the project owner." One toast for a
 * refusal, even when the screen's own error handling reports it too (SPEC37 §6.3).
 */
export const showAccessDeniedToast = () => {
  const now = Date.now();
  if (now - lastAccessDeniedToast < ACCESS_DENIED_TOAST_GAP_MS) return;
  lastAccessDeniedToast = now;
  toast({
    variant: "destructive",
    title: tStatic(I18N_MODULE, "USE_TOAST.FAILED"),
    description: getFeatureAccessDeniedMessage(),
  });
};

/** `errors` is the reasons themselves, or the failed request that carries them under `errors`. */
export const showErrorToast = ({ title, errors: failure, customMessages }: ErrorToastOptions) => {
  const errors = isErrorWithErrors(failure) ? failure.errors : failure;
  if (isFeatureAccessDenied(errors)) {
    showAccessDeniedToast();
    return;
  }
  const message = handleErrorMessages(errors, customMessages);
  const refusedByPlan = isBillingRefusal(errors);
  toast({
    variant: "destructive",
    title: title ?? tStatic(I18N_MODULE, "USE_TOAST.FAILED"),
    description: Array.isArray(message)
      ? message.map((item, index) => <div key={index}>{item}</div>)
      : message,
    // The project's plan refused the operation: billing's message says why, the button leads to the
    // page where the plan is changed.
    action: refusedByPlan ? <UpgradePlanAction /> : undefined,
    duration: refusedByPlan ? BILLING_REFUSAL_TOAST_MS : undefined,
  });
};
function UpgradePlanAction() {
  const label = tStatic(I18N_MODULE, "USE_TOAST.UPGRADE_PLAN");
  return (
    <ToastAction altText={label} onClick={openSubscriptionUsage}>
      {label}
    </ToastAction>
  );
}
function useToast() {
  const [state, setState] = React.useState<State>(memoryState);
  React.useEffect(() => {
    listeners.push(setState);
    return () => {
      const index = listeners.indexOf(setState);
      if (index > -1) {
        listeners.splice(index, 1);
      }
    };
  }, []);
  return {
    ...state,
    toast,
    dismiss: (toastId?: string) => dispatch({ type: "DISMISS_TOAST", toastId }),
  };
}
export { useToast, toast };
