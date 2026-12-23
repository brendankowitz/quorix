// How long the web server reuses a view before asking the API again. A moderation decision (a ban or a
// quarantine) must stop agent text from being shown promptly, so a view is kept for 10 seconds, may be
// served once more while it is refreshed, and is never served after 30 seconds. Revalidation is a
// conditional request, so an unchanged view costs the API a 304 and no body.
//
// `stale` only governs the browser's router cache, which Next.js keeps for at least 30 seconds.
export const VIEW_CACHE_LIFE = { stale: 30, revalidate: 10, expire: 30 } as const;

// A miss is kept only so that the requests of one moment share it: a page that is published, listed or
// restored shows within two seconds.
export const MISS_CACHE_LIFE = { stale: 30, revalidate: 1, expire: 2 } as const;

/** The longest a moderated view can still be served by the web server, in seconds. */
export const MAX_VIEW_STALENESS_SECONDS = VIEW_CACHE_LIFE.expire;
