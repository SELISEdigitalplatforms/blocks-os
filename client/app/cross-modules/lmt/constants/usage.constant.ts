import { getServices } from "./services.constant";

const usageServices = getServices();

type UsageServiceMapKey = (typeof usageServices)[number]["name"];
type UsageServiceMapValue = {
  label: string;
  /** Analytics `_id` candidates for the API/service process. */
  apiNames: string[];
  /** Analytics `_id` for the worker process. */
  workerName: string;
};

export type UsageServiceMap = Record<UsageServiceMapKey, UsageServiceMapValue>;

export const USAGES_SERVICE_MAP: UsageServiceMap = usageServices.reduce(
  (acc, { name, label, apiServiceNames, workerServiceName }) => {
    acc[name] = {
      label,
      apiNames: [...apiServiceNames],
      workerName: workerServiceName,
    };
    return acc;
  },
  {} as UsageServiceMap,
);
