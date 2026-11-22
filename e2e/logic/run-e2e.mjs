#!/usr/bin/env node
/**
 * Run the enabled logic features in order (one login, stop on the first failure), with this folder's
 * playwright.config.ts. Edit features.mjs or set E2E_FEATURES=overview,schedules.
 *
 * Extra CLI args are forwarded to Playwright (e.g. --headed, --ui, --debug).
 */
import { runFolderFeatures } from "../scripts/run-folder-features.mjs";
import { resolveEnabledFeatures } from "./features.mjs";

runFolderFeatures(import.meta.url, resolveEnabledFeatures());
