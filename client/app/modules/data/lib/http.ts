import { api, externalClient } from "@/lib/http-client";

export { HttpError } from "@seliseblocks/genesis-os/lib";

/** Data endpoints: base `/api/data`, so a path is what the old data host served after `/api`. */
export const http = api.data;

/** IAM (external): base from `BLOCKS_IAM_BASE_URL`. */
export const serviceInstances = {
  get idpService() {
    return externalClient("iam");
  },
};
