"use client";

import { FieldSchema } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";

// The key button itself is shared by every module that offers it (workflow inspector, scheduler form).
export { SecretPicker } from "@/modules/logic/components/secret-picker";

/**
 * Whether `field`'s inputs show the in-field `{{$VAR.name}}` key button: on by default for every
 * expression-highlighted input, off with `variablePicker: false` on the schema or `enabled` false
 * (the component's `variablePicker` prop), and always hidden while the field is read-only or
 * disabled.
 */
export const showsVariablePicker = (field: FieldSchema, readOnly?: boolean, enabled = true) =>
  enabled && field.variablePicker !== false && !readOnly && field.disabled !== true;

/** Label used in the picker's accessible name. */
export const pickerTarget = (field: FieldSchema, suffix?: string) =>
  [field.label || field.key, suffix].filter(Boolean).join(" ");
