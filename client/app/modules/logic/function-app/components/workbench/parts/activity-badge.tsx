/** Counts above this show as "99+" on an activity bar icon. */
export const BADGE_MAX = 99;

/** "7", or "99+" above BADGE_MAX. */
export const badgeText = (count: number) => (count > BADGE_MAX ? `${BADGE_MAX}+` : String(count));

/**
 * A count on an activity bar icon. Shows nothing for 0 or less (and for no count: not loaded or not readable). `label`
 * is the full sentence screen readers hear with the icon's name, e.g. "3 events need you".
 */
export const ActivityBadge = ({ count, label, tone }: Readonly<{ count: number | null; label: string; tone?: "error" }>) => {
  if (!count || count <= 0) return null;
  return (
    <span className="wb-act-badge" data-tone={tone}>
      <span aria-hidden="true">{badgeText(count)}</span>
      <span className="sr-only">{`, ${label}`}</span>
    </span>
  );
};
