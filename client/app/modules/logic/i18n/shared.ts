import { registerTranslations } from "@seliseblocks/genesis-os/i18n";
import shared from "@/modules/logic/i18n/logic.shared.en.json";

/**
 * The small `logic.shared` namespace on its own, for what the console's main bundle carries (the side-nav group and the
 * page placeholder). The other namespaces (about 240 kB of English) register with the pages, in `./index`.
 */
export const SHARED_MODULE = "logic.shared";

registerTranslations(SHARED_MODULE, shared);
