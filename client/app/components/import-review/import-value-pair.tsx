import { useT } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";

/** The two sides of a short value, as plain text. */
export const ImportValuePair = ({
  mine,
  incoming,
}: {
  mine: string | null | undefined;
  incoming: string | null | undefined;
}) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <div className="grid gap-3 text-xs sm:grid-cols-2">
      {(
        [
          [t("IMPORT_VALUE_PAIR.MINE_HERE_NOW"), mine],
          [t("IMPORT_VALUE_PAIR.INCOMING_FILE"), incoming],
        ] as const
      ).map(([title, value]) => (
        <div key={title} className="min-w-0">
          <p className="mb-1 font-medium text-medium-emphasis">{title}</p>
          {value === null || value === undefined ? (
            <span className="italic text-muted-foreground">{t("IMPORT_VALUE_PAIR.NOT_SET")}</span>
          ) : (
            <pre className="max-h-40 overflow-auto whitespace-pre-wrap break-all font-mono">
              {value}
            </pre>
          )}
        </div>
      ))}
    </div>
  );
};
