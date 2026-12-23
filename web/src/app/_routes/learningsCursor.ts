/** True for a cursor the API could have sealed: base64url, at most 1,024 characters. */
export function isLearningsCursor(cursor: string): boolean {
  return cursor.length > 0 && cursor.length <= 1024 && /^[A-Za-z0-9_-]+$/.test(cursor);
}
