import { format } from "date-fns";

/**
 * The data area's date-time format: "30 Aug 2026, 19:09", in the viewer's timezone. Month names
 * avoid the dd/MM vs MM/dd ambiguity of an all-numeric format.
 */
export const DATE_TIME_FORMAT = "d MMM yyyy, HH:mm";

const EMPTY = "—";

/** A timestamp (ISO string or Date) as "30 Aug 2026, 19:09"; "—" when missing or invalid. */
export const formatDateTime = (value: string | Date | null | undefined): string => {
  if (value === null || value === undefined || value === "") return EMPTY;
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? EMPTY : format(date, DATE_TIME_FORMAT);
};
