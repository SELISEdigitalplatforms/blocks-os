const DATA_GATEWAY_SUBPATH = "/DataGateway";

// DataGateway Configuration endpoints. There is at most one configuration (per the ambient
// tenant) - the controller has no list or Delete action, only GetConfig and SaveConfig, plus the
// read-only check whether the current data source can run all-or-nothing batches.
export const DATA_GATEWAY_CONFIG_ENDPOINTS = {
  GET_CONFIG: `/api${DATA_GATEWAY_SUBPATH}/GetConfig`,
  SAVE_CONFIG: `/api${DATA_GATEWAY_SUBPATH}/SaveConfig`,
  GET_ATOMIC_BATCH_AVAILABILITY: `/api${DATA_GATEWAY_SUBPATH}/GetAtomicBatchAvailability`,
} as const;
