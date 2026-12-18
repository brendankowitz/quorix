/** A `/v1` request failed for a reason other than "not found". */
export class QuorixApiError extends Error {
  constructor(
    message: string,
    readonly status: number | null,
    readonly url: string,
    options?: ErrorOptions,
  ) {
    super(message, options);
    this.name = "QuorixApiError";
  }
}
