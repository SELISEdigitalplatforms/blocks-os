import type {
  ISchemaImportPreview,
  ISchemaImportPreviewRow,
} from "@/modules/data/data-gateway/models/schema-import-export-notification";

/** A preview row with defaults; tests override what they look at. */
export const previewRow = (
  row: Partial<ISchemaImportPreviewRow> & { schemaName: string },
): ISchemaImportPreviewRow => ({
  status: "new",
  reasonCode: null,
  reasons: [],
  currentFingerprint: null,
  requires: [],
  warnings: [],
  changes: [],
  ...row,
});

/** Spec example 1: Order changed (requires Customer), Customer new, Tag same, Old blocked. */
export const exampleRows = (): ISchemaImportPreviewRow[] => [
  previewRow({
    schemaName: "Order",
    status: "changed",
    currentFingerprint: "fp-order",
    requires: ["Customer"],
    changes: [
      {
        field: "field:total.type",
        label: "Field total type",
        kind: "changed",
        mine: "Int",
        incoming: "Float",
      },
      {
        field: "policy:rls:p1:READ",
        label: "Policy p1",
        kind: "added",
        mine: null,
        incoming: '{"priority":1}',
      },
    ],
  }),
  previewRow({ schemaName: "Customer", status: "new" }),
  previewRow({ schemaName: "Tag", status: "same", currentFingerprint: "fp-tag" }),
  previewRow({
    schemaName: "Old",
    status: "blocked",
    reasonCode: "ambiguousMatch",
    reasons: ["Two schemas use the collection old_items."],
  }),
];

export const examplePreview = (rows = exampleRows()): ISchemaImportPreview => ({
  format: "v2",
  contentHash: "hash-1",
  options: ["Fields", "AccessPolicies", "Validations", "Indexes"],
  rows,
});

/** H12: a legacy file turning IsUniqueData off drops the auto-managed unique index `email_1`. */
export const legacyPreviewWithIndexDrop = (): ISchemaImportPreview => ({
  format: "legacy",
  contentHash: null,
  options: null,
  rows: [
    previewRow({
      schemaName: "Person",
      status: "changed",
      currentFingerprint: "fp-person",
      warnings: [{ index: "code_1", code: "couldNotCheck" }],
      changes: [
        {
          field: "field:email.isUniqueData",
          label: "Field email isUniqueData",
          kind: "changed",
          mine: "true",
          incoming: "false",
        },
        {
          field: "index:email_1",
          label: "Index email_1",
          kind: "removed",
          mine: '{"fields":[{"direction":1,"fieldName":"email"}],"isUnique":true,"name":"email_1"}',
          incoming: null,
        },
      ],
    }),
  ],
});
