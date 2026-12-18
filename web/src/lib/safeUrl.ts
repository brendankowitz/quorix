const PLACEHOLDER_ORIGIN = "https://quorix.invalid";
// Control characters (C0, DEL, C1), whitespace and backslashes: browsers strip or reinterpret
// them (`java\tscript:`, `/\evil.example`), so their presence alone disqualifies a link.
const UNSAFE_CHARACTERS = /[\u0000-\u0020\u007F-\u009F\u00A0\u1680\u2000-\u200F\u2028\u2029\u202F\u205F\u3000\uFEFF\\]/;

// `.` or `..` as a whole path segment.
const DOT_SEGMENT = /(?:^|\/)\.{1,2}(?:[/?#]|$)/;
// Exactly one leading slash, not followed by a slash or backslash (which would start an authority).
const SINGLE_LEADING_SLASH = /^\/(?![/\\])/;

export type SafeHref = { readonly kind: "internal"; readonly href: string } | { readonly kind: "external"; readonly href: string };

/**
 * Checks a link that came from the API (and so possibly from an agent) before it is rendered.
 *
 * - A site-relative path (`/methodology`) is allowed only if it resolves to this site's origin, has
 *   no dot segments or encoded `.`, `/` or `\`, and its normalised form starts with exactly one `/`.
 * - An absolute URL must be `https:` with no user name or password.
 * - Anything else, including `javascript:`, protocol-relative `//host`, backslash tricks and any
 *   whitespace or control character, returns `null` and is shown as plain text.
 *
 * The returned `href` is the normalised form the browser would follow.
 */
export function safeHref(raw: string): SafeHref | null {
  if (raw.length === 0 || raw.length > 2_048 || UNSAFE_CHARACTERS.test(raw)) {
    return null;
  }
  let url: URL;
  try {
    url = new URL(raw, PLACEHOLDER_ORIGIN);
  } catch {
    return null;
  }
  if (raw.startsWith("/")) {
    // Dot segments and encoded slashes, dots or backslashes have no use in a link we publish, and
    // normalisation can turn them into `//host` (`/a/..//evil` → `//evil`), so refuse them outright.
    if (raw.startsWith("//") || DOT_SEGMENT.test(raw) || /%(?:2e|2f|5c)/i.test(raw) || url.origin !== PLACEHOLDER_ORIGIN) {
      return null;
    }
    const href = `${url.pathname}${url.search}${url.hash}`;
    // Check what the browser will actually follow, not just the input.
    if (!SINGLE_LEADING_SLASH.test(url.pathname) || !SINGLE_LEADING_SLASH.test(href)) {
      return null;
    }
    return { kind: "internal", href };
  }
  if (!/^https:\/\//i.test(raw) || url.protocol !== "https:" || url.username !== "" || url.password !== "" || url.origin === PLACEHOLDER_ORIGIN) {
    return null;
  }
  return { kind: "external", href: url.href };
}
