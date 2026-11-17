/**
 * i18n modules of the data console module. English lives here (`<module>.en.json`); other languages come from the
 * localization service. The data console's IDP template namespaces (`data.idp.*`) are not carried: that code was
 * never routed.
 *
 * - `data.console`: service-logs and pages
 * - `data.gateway.access`, `data.gateway.analytics`, `data.gateway.schema`, `data.gateway.validation`: data-gateway
 * - `data.shared`: components, hooks, lib, store
 * - `data.storage`: storage
 */
import { registerTranslations } from "@seliseblocks/genesis-os/i18n";
// `data.fallback` (the page loading fallback) registers itself: it is needed before this file loads.
import "./fallback";
import consoleApp from "./data.console.en.json";
import gatewayAccess from "./data.gateway.access.en.json";
import gatewayAnalytics from "./data.gateway.analytics.en.json";
import gatewaySchema from "./data.gateway.schema.en.json";
import gatewayValidation from "./data.gateway.validation.en.json";
import shared from "./data.shared.en.json";
import storage from "./data.storage.en.json";

registerTranslations("data.console", consoleApp);
registerTranslations("data.gateway.access", gatewayAccess);
registerTranslations("data.gateway.analytics", gatewayAnalytics);
registerTranslations("data.gateway.schema", gatewaySchema);
registerTranslations("data.gateway.validation", gatewayValidation);
registerTranslations("data.shared", shared);
registerTranslations("data.storage", storage);
