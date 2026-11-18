/**
 * i18n modules of the monitor console module. English lives here (`<module>.en.json`); other
 * languages come from the localization service. Keys are unchanged from the old monitor console.
 *
 * - `monitor.shared`: components/common, constants, hooks, utils, routes, layouts, side-nav labels
 * - `monitor.monitors`: pages/monitor, components/monitor, constants/monitor.constant.ts, constants/alert.constant.ts
 * - `monitor.alerts`: components/alert, hooks/use-alerts.ts, models/alerts.model.ts
 * - `monitor.console`: pages/incidents, components/incident
 * - `monitor.alert-recipients`: pages/alert-recipients, components/alert-recipients
 * - `monitor.repos`: pages/repos, components/repos
 */
import { registerTranslations } from "@seliseblocks/genesis-os/i18n";
import alertRecipients from "./monitor.alert-recipients.en.json";
import alerts from "./monitor.alerts.en.json";
import consoleApp from "./monitor.console.en.json";
import monitors from "./monitor.monitors.en.json";
import repos from "./monitor.repos.en.json";
import shared from "./monitor.shared.en.json";

registerTranslations("monitor.alert-recipients", alertRecipients);
registerTranslations("monitor.alerts", alerts);
registerTranslations("monitor.console", consoleApp);
registerTranslations("monitor.monitors", monitors);
registerTranslations("monitor.repos", repos);
registerTranslations("monitor.shared", shared);
