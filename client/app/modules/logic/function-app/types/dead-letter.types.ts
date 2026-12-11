/** One background item that failed for good and went to Failed items (the service's dead-letter queue). */
export interface DlqItem {
  id: string;
  /** Empty when the item could not be read. */
  functionId: string;
  type: string;
  error: string;
  /** ISO time. */
  failedAt: string;
  /** Attempt number of the last try; 0 = the first run. */
  attempts: number;
  /** Payload size in bytes. */
  size: number;
  replayable: boolean;
}

/** A page of Failed items, newest first, with the limits the service keeps. */
export interface DlqPage {
  items: DlqItem[];
  total: number;
  page: number;
  size: number;
  maxEntries: number;
  keepDays: number;
}
