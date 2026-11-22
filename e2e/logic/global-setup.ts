import { patchServedAreaBaseUrl } from "../support/area-runtime-config";

/** Point a locally served console's logic area at E2E_BASE_URL; a no-op against a deployed host. */
export default function globalSetup() {
  patchServedAreaBaseUrl("BLOCKS_LOGIC_BASE_URL");
}
