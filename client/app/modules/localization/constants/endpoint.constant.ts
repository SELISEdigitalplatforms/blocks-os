
const KEY_SUBPATH = "/Key";
const MODULE_SUBPATH = "/Module";
const LANGUAGE_SUBPATH = "/Language";
const ASSISTANT_SUBPATH = "/Assistant";
const CONFIG_SUBPATH = "/Config";
const GLOSSARY_SUBPATH = "/Glossary";

// Language Key endpoints
export const LANGUAGE_KEY_ENDPOINTS = {
  GETS: `${KEY_SUBPATH}/Gets`,
  GET: `${KEY_SUBPATH}/Get`,
  SAVE: `${KEY_SUBPATH}/Save`,
  SAVE_KEYS: `${KEY_SUBPATH}/SaveKeys`,
  DELETE: `${KEY_SUBPATH}/Delete`,
  DELETE_KEYS: `${KEY_SUBPATH}/DeleteKeys`,
  TRANSLATE_KEYS: `${KEY_SUBPATH}/TranslateKeys`,
  GENERATE_UILM_FILE: `${KEY_SUBPATH}/GenerateUilmFile`,
  TRANSLATE_ALL: `${KEY_SUBPATH}/TranslateAll`,
  TRANSLATE_KEY: `${KEY_SUBPATH}/TranslateKey`,
  UILM_IMPORT: `${KEY_SUBPATH}/UilmImport`,
  UILM_IMPORT_PREVIEW: `${KEY_SUBPATH}/UilmImportPreview`,
  UILM_IMPORT_REVIEW_KEYS: `${KEY_SUBPATH}/UilmImportReviewKeys`,
  UILM_IMPORT_REVIEW: `${KEY_SUBPATH}/UilmImportReview`,
  UILM_IMPORT_OPEN_REVIEW: `${KEY_SUBPATH}/UilmImportOpenReview`,
  UILM_IMPORT_CANCEL_REVIEW: `${KEY_SUBPATH}/UilmImportCancelReview`,
  UILM_EXPORT: `${KEY_SUBPATH}/UilmExport`,
  GET_TIMELINE: `${KEY_SUBPATH}/GetTimeline`,
  GET_EXPORT_HISTORY: `${KEY_SUBPATH}/GetUilmExportedFiles`,
  GET_EXPORT: `${KEY_SUBPATH}/GetUilmExport`,
  ROLLBACK: `${KEY_SUBPATH}/RollBack`,
  GET_LOCALIZATION_TIMELINE: `${KEY_SUBPATH}/GetLocalizationTimeline`,
  GET_TIMELINE_BY_OPERATION_ID: `${KEY_SUBPATH}/GetTimelineByOperationId`,
  GET_DUPLICATE_SUMMARY: `${KEY_SUBPATH}/GetDuplicateSummary`,
  ENFORCE_UNIQUENESS: `${KEY_SUBPATH}/EnforceUniqueness`,
} as const;

// Language Module endpoints
export const LANGUAGE_MODULE_ENDPOINTS = {
  GETS: `${MODULE_SUBPATH}/GetModulesForCurrentTenant`,
  SAVE: `${MODULE_SUBPATH}/Save`,
  DELETE: `${MODULE_SUBPATH}/Delete`,
  TAG_GLOSSARY: `${MODULE_SUBPATH}/TagGlossary`,
} as const;

// Language endpoints
export const LANGUAGE_ENDPOINTS = {
  GETS: `${LANGUAGE_SUBPATH}/GetLanguagesForCurrentTenant`,
  SAVE: `${LANGUAGE_SUBPATH}/Save`,
  DELETE: `${LANGUAGE_SUBPATH}/Delete`,
  SET_DEFAULT: `${LANGUAGE_SUBPATH}/SetDefault`,
} as const;

// Language Assistant endpoints
export const LANGUAGE_ASSISTANT_ENDPOINTS = {
  GET_TRANSLATION_SUGGESTION: `${ASSISTANT_SUBPATH}/GetTranslationSuggestion`,
  GET_AI_MODELS: `${ASSISTANT_SUBPATH}/Models`,
  AI_SETTINGS: `${ASSISTANT_SUBPATH}/Settings`,
} as const;

// Config endpoints
export const CONFIG_ENDPOINTS = {
  GET_WEBHOOK: `${CONFIG_SUBPATH}/GetWebHookForCurrentTenant`,
  SAVE_WEBHOOK: `${CONFIG_SUBPATH}/SaveWebHook`,
} as const;

// Glossary endpoints
export const GLOSSARY_ENDPOINTS = {
  GET: `${GLOSSARY_SUBPATH}/Get`,
  GETS: `${GLOSSARY_SUBPATH}/Gets`,
  SAVE: `${GLOSSARY_SUBPATH}/Save`,
  DELETE: `${GLOSSARY_SUBPATH}/Delete`,
  GET_SUGGESTED_GLOSSARIES: `${GLOSSARY_SUBPATH}/GetSuggestedGlossaries`,
  GET_BY_IDS: `${GLOSSARY_SUBPATH}/GetByIds`,
  USAGE: `${GLOSSARY_SUBPATH}/Usage`,
  MATCH: `${GLOSSARY_SUBPATH}/Match`,
  HISTORY: `${GLOSSARY_SUBPATH}/History`,
  RESTORE: `${GLOSSARY_SUBPATH}/Restore`,
} as const;
