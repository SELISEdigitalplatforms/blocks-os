// i18n modules of the localization console module. English is bundled from the files below; German comes from the
// localization service (seeded from the i18n seed's de/ folder).
//
//   localization.glossary        components/glossary, components/modals/{glossary,tag-glossary-modal,
//                                edit-key-glossary}, glossary hooks/utils
//   localization.keys            pages/{add-new-language-key,key-details}, components/view-details,
//                                modals/{edit-translation,delete-language-key,auto-translate,gpt-prompt}
//   localization.language-table  pages/language-table, components/language-table-toolbar
//   localization.modules         pages/modules, modals/{new-module,edit-module,delete-module-modal,new-language,edit-route}
//   localization.shared          shared components, page layout, hooks, lib, constants, routes, navigation
//   localization.tools           pages/{configure,export-history,extension-guides,wordpress-plugin-guide,timeline,
//                                localization-timeline,activity-log}, components/import-language-file, modals/export-key
import { registerTranslations } from "@seliseblocks/genesis-os/i18n";
import glossary from "./localization.glossary.en.json";
import keys from "./localization.keys.en.json";
import languageTable from "./localization.language-table.en.json";
import modules from "./localization.modules.en.json";
import shared from "./localization.shared.en.json";
import tools from "./localization.tools.en.json";

// Bundled English for every module. German comes from the remote dictionary.
export const bundledModules: Record<string, Record<string, string>> = {
  "localization.glossary": glossary,
  "localization.keys": keys,
  "localization.language-table": languageTable,
  "localization.modules": modules,
  "localization.shared": shared,
  "localization.tools": tools,
};

for (const [module, dictionary] of Object.entries(bundledModules)) {
  registerTranslations(module, dictionary);
}
