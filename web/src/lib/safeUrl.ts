const PLACEHOLDER_ORIGIN = "https://quorix.invalid";
// Control characters (C0, DEL, C1), whitespace and backslashes: browsers strip or reinterpret
// them (`java\tscript:`, `/\evil.example`), so their presence alone disqualifies a link.
const UNSAFE_CHARACTERS = /[\u0000-\u0020\u007F-\u009F\u00A0\u1680\u2000-\u200F\u2028\u2029\u202F\u205F\u3000\uFEFF\\]/;

export type SafeHref = { readonly kind: "internal"; readonly href: string } | { readonly kind: "external"; readonly href: string };

/**
 * Checks a link that came from the API (and so possibly from an agent) before it is rendered.
 *
 * - A site-relative path (`/methodology`) is allowed only if it resolves to this site's origin.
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
    if (url.origin !== PLACEHOLDER_ORIGIN || raw.startsWith("//")) {
      return null;
    }
    return { kind: "internal", href: `${url.pathname}${url.search}${url.hash}` };
  }
  if (!/^https:\/\//i.test(raw) || url.protocol !== "https:" || url.username !== "" || url.password !== "" || url.origin === PLACEHOLDER_ORIGIN) {
    return null;
  }
  return { kind: "external", href: url.href };
}
