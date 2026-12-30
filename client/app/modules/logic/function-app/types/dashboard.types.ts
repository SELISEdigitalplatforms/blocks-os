/** Totals of a time range (Function BE `GET /stats/summary`): all instances summed; p50/p95 of the whole range. */
export interface IStatsTotals {
  count: number;
  errors: number;
  coldStarts: number;
  avgMs: number;
  maxMs: number;
  p50Ms: number;
  p95Ms: number;
}

export interface IFunctionStatsTotals extends IStatsTotals {
  functionId: string;
}

/** `GET /stats/summary` answer: the project's totals of [from, to) and each function that ran, most calls first. */
export interface IStatsSummary {
  from: string;
  to: string;
  total: IStatsTotals;
  functions: IFunctionStatsTotals[];
}
