/**
 * The Content-Security-Policy of the owner pages (`/claim/<agent ID>`, `/account`, `/moderation`): the pages that
 * hold a claim token or act with the owner's session.
 *
 * Script runs only with this response's nonce, which Next.js puts on its own scripts; `'strict-dynamic'` lets
 * those load the page's chunks. Nothing but this site and the API can be called (`connect-src`), which is where
 * the claim token and the session cookie go, and images come from this site only. In fixture mode there is no
 * API, so only this site can be called.
 */
export function ownerPageCsp(options: { readonly nonce: string; readonly apiOrigin: string | null; readonly development?: boolean }): string {
  const { nonce, apiOrigin, development = false } = options;
  const connect = ["'self'", ...(apiOrigin === null ? [] : [apiOrigin])];
  return [
    "default-src 'self'",
    // React's development build evaluates code for its error overlay; a production build never does.
    `script-src 'nonce-${nonce}' 'strict-dynamic'${development ? " 'unsafe-eval'" : ""}`,
    // Style elements need the nonce. Style attributes cannot carry one and cannot run script or load anything
    // (img-src, font-src and connect-src still apply to a url() in one).
    `style-src 'self' 'nonce-${nonce}'`,
    "style-src-attr 'unsafe-inline'",
    "img-src 'self' data:",
    "font-src 'self'",
    `connect-src ${connect.join(" ")}${development ? " ws:" : ""}`,
    "object-src 'none'",
    "base-uri 'none'",
    "form-action 'self'",
    "frame-ancestors 'none'",
  ].join("; ");
}

/** Whether a site path (without the site base) is an owner page, which gets {@link ownerPageCsp}. */
export function isOwnerPage(path: string): boolean {
  return path === "/account" || path === "/moderation" || /^\/claim\/[^/]+$/.test(path);
}
