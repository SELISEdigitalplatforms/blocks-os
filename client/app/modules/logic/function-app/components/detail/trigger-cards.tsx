import { useProjectStore } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { getProxyPublicHost } from "@/modules/logic/proxy/constants/proxy.constant";
import { FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import { isSameFunctionHost } from "@/modules/logic/function-app/utils/playground/model";

/** Segmented choice (the OS settings pill style). */
export const Segmented = <T extends string>({
  value,
  options,
  onChange,
  label,
}: {
  value: T;
  options: { value: T; label: string }[];
  onChange: (value: T) => void;
  label: string;
}) => (
  <fieldset className="m-0 inline-flex min-w-0 overflow-hidden rounded-md border p-0" aria-label={label}>
    {options.map((option) => (
      <button
        key={option.value}
        type="button"
        aria-pressed={value === option.value}
        className={cn(
          "px-3 py-1.5 text-xs font-semibold",
          value === option.value ? "bg-primary text-white" : "bg-background text-medium-emphasis hover:bg-muted",
        )}
        onClick={() => onChange(option.value)}
      >
        {option.label}
      </button>
    ))}
  </fieldset>
);

/** The address callers use: the public API host, `/api/fn` and the route (or the function id). */
export const useCallAddress = (path: string) => {
  const project = useProjectStore().selectedProject;
  return `${getProxyPublicHost(project)}${FUNCTION_CALL_PREFIX}${path}`;
};

/** True when this page runs on the host that serves `/api/fn`, so sign-in by the browser cookie can work. */
export const useSameFunctionHost = () => {
  const project = useProjectStore().selectedProject;
  return isSameFunctionHost(getProxyPublicHost(project));
};
