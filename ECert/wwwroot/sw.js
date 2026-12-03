/*
 * ECert service worker.
 * Served from /sw.js so its scope covers the whole origin (public/student + admin).
 *
 * Caching policy:
 *  - Install-time shell cache: offline page is mandatory; manifests/icons are best-effort.
 *  - Public/admin navigations: network-first, never cached; offline fallback is /offline.html.
 *  - Portal pages (/portal and /portal/*): network-first, successful HTML copies are cached in
 *    PORTAL_CACHE so the student app keeps working offline.
 *  - Portal JSON (/api/portal/*, GET only): network-first with a cached fallback.
 *  - Static assets (/css/, /js/, /icons/, /lib/): cache-first, same-origin GET only.
 *  - Everything else (API JSON, forms, session/CSRF, admin/login HTML): network-only.
 *  - Never cache responses marked `Cache-Control: no-store`, opaque, 206, or login redirects.
 */

const SHELL_CACHE = 'ecert-shell-v2';
const PORTAL_CACHE = 'ecert-portal-v2';
const SHELL_PREFIX = 'ecert-shell-';
const PORTAL_PREFIX = 'ecert-portal-';
const OFFLINE_URL = '/offline.html';
const PORTAL_HTML_MAX_AGE_MS = 24 * 60 * 60 * 1000;

const PRECACHE_REQUIRED = [OFFLINE_URL];

const PRECACHE_OPTIONAL = [
    '/manifest.webmanifest',
    '/student-manifest.webmanifest',
    '/admin-manifest.webmanifest',
    '/icons/student/icon-192.png',
    '/icons/student/icon-512.png',
    '/icons/admin/icon-192.png',
    '/icons/admin/icon-512.png'
];

const STATIC_PREFIXES = ['/css/', '/js/', '/icons/', '/lib/', '/fonts/'];

const PORTAL_AUTH_PATHS = [
    '/portal/login',
    '/portal/otp',
    '/portal/verify',
    '/portal/forgot-password',
    '/portal/set-password',
    '/portal/reset-password',
    '/portal/logout'
];

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(SHELL_CACHE);

        // The offline page must exist, otherwise install legitimately fails.
        await cache.addAll(PRECACHE_REQUIRED.map((url) => new Request(url, { cache: 'reload' })));

        // Optional shell assets must never brick the service worker.
        await Promise.allSettled(
            PRECACHE_OPTIONAL.map((url) => cache.add(new Request(url, { cache: 'reload' })))
        );

        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => {
                    const staleShell = key.startsWith(SHELL_PREFIX) && key !== SHELL_CACHE;
                    const stalePortal = key.startsWith(PORTAL_PREFIX) && key !== PORTAL_CACHE;
                    return staleShell || stalePortal;
                })
                .map((key) => caches.delete(key))
        );

        // Drop portal HTML older than the (now 24h) window so a stale page is never served.
        await pruneStalePortalEntries();
        await self.clients.claim();
    })());
});

self.addEventListener('message', (event) => {
    if (!event.data) return;

    if (event.data.type === 'SKIP_WAITING') {
        self.skipWaiting();
        return;
    }

    if (event.data.type === 'CLEAR_PORTAL_CACHE') {
        event.waitUntil(Promise.all([deletePortalCaches(), deletePortalIndexedDb()]));
    }
});

function isSameOrigin(url) {
    return url.origin === self.location.origin;
}

function isStaticAsset(url) {
    return STATIC_PREFIXES.some((prefix) => url.pathname.startsWith(prefix));
}

function isNavigationRequest(request) {
    return request.mode === 'navigate' || request.destination === 'document';
}

function isPortalAuthPath(pathname) {
    return PORTAL_AUTH_PATHS.some(
        (path) => pathname === path || pathname.startsWith(path + '/')
    );
}

function isPortalPagePath(pathname) {
    if (pathname !== '/portal' && !pathname.startsWith('/portal/')) return false;
    return !isPortalAuthPath(pathname);
}

function isPortalPage(url) {
    return isSameOrigin(url) && isPortalPagePath(url.pathname);
}

function isPortalApi(url) {
    return isSameOrigin(url) && url.pathname.startsWith('/api/portal/');
}

function isPortalLogoutRequest(request) {
    if (request.method !== 'POST') return false;
    try {
        const url = new URL(request.url);
        return isSameOrigin(url) && url.pathname === '/portal/logout';
    } catch (_) {
        return false;
    }
}

function hasNoStore(response) {
    const cacheControl = (response.headers.get('cache-control') || '').toLowerCase();
    return cacheControl.includes('no-store');
}

function finalPath(response) {
    try {
        if (!response.url) return '';
        return new URL(response.url).pathname;
    } catch (_) {
        return '';
    }
}

function isFreshPortalResponse(response) {
    if (!response) return false;
    const date = response.headers.get('date');
    if (!date) return true;
    const savedAt = Date.parse(date);
    if (!Number.isFinite(savedAt)) return true;
    return Date.now() - savedAt <= PORTAL_HTML_MAX_AGE_MS;
}

async function pruneStalePortalEntries() {
    try {
        const cache = await caches.open(PORTAL_CACHE);
        const requests = await cache.keys();
        await Promise.all(requests.map(async (request) => {
            const cached = await cache.match(request);
            if (cached && !isFreshPortalResponse(cached)) {
                await cache.delete(request);
            }
        }));
    } catch (_) {
        // Cache API unavailable or the cache is being written; the freshness check still guards reads.
    }
}

async function deletePortalIndexedDb() {
    try {
        if (!self.indexedDB) return;
        await new Promise((resolve) => {
            const request = self.indexedDB.deleteDatabase('ecert-portal');
            request.onsuccess = () => resolve();
            request.onerror = () => resolve();
            request.onblocked = () => resolve();
        });
    } catch (_) {
        // IndexedDB unavailable: nothing to delete.
    }
}

async function notifySessionExpired() {
    await Promise.all([deletePortalCaches(), deletePortalIndexedDb()]);
    try {
        const clientList = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        clientList.forEach((client) => {
            try {
                client.postMessage({ type: 'PORTAL_SESSION_EXPIRED' });
            } catch (_) {
                // A closing client must not break cleanup.
            }
        });
    } catch (_) {
        // matchAll is best-effort.
    }
}

function isCacheableResponse(response) {
    if (!response || !response.ok) return false;
    if (response.type === 'opaque' || response.status === 206) return false;
    if (hasNoStore(response)) return false;

    // Never persist HTML for public/admin pages; portal HTML is handled separately below.
    const contentType = (response.headers.get('content-type') || '').toLowerCase();
    if (contentType.includes('text/html')) return false;

    return true;
}

function isCacheablePortalPage(response) {
    if (!response || !response.ok || response.status !== 200) return false;
    if (response.type === 'opaque' || response.type === 'opaqueredirect') return false;
    if (hasNoStore(response)) return false;

    const contentType = (response.headers.get('content-type') || '').toLowerCase();
    if (!contentType.includes('text/html')) return false;

    // Never cache a login/auth redirect, and never cache a page outside the portal scope.
    const path = finalPath(response);
    if (response.redirected) {
        if (!path || !isPortalPagePath(path)) return false;
    }
    if (path && !isPortalPagePath(path)) return false;

    // The profile holds identity and contact details and is explicitly served no-store. Exclude
    // the whole subtree so new profile sections can never be captured by the portal cache.
    if (path === '/portal/profile' || path.startsWith('/portal/profile/')) return false;

    // Registration pages carry identity, fees and consent data and are served no-store. Never let
    // the portal cache hold a form or a confirmation page.
    if (path === '/portal/registration' || path.startsWith('/portal/registration/')) return false;

    // The content opener is an authenticated redirect that records a read. It is never a page to
    // replay from a shared cache.
    if (path === '/portal/content' || path.startsWith('/portal/content/')) return false;

    return true;
}

function isCacheablePortalApi(response) {
    if (!response || !response.ok) return false;
    if (response.type === 'opaque' || response.status === 206) return false;
    if (hasNoStore(response)) return false;

    const contentType = (response.headers.get('content-type') || '').toLowerCase();
    if (!contentType.includes('application/json')) return false;

    const path = finalPath(response);
    if (path && isPortalAuthPath(path)) return false;

    return true;
}

async function putInCache(request, response) {
    if (!isCacheableResponse(response)) return;
    try {
        const cache = await caches.open(SHELL_CACHE);
        await cache.put(request, response.clone());
    } catch (_) {
        // Quota errors, uncloneable bodies, etc. must never break the response path.
    }
}

async function putInPortalCache(request, response) {
    try {
        const cache = await caches.open(PORTAL_CACHE);
        await cache.put(request, response.clone());
    } catch (_) {
        // Quota errors, uncloneable bodies, etc. must never break the response path.
    }
}

async function matchPortalCache(request) {
    try {
        const cache = await caches.open(PORTAL_CACHE);
        return await cache.match(request, { ignoreVary: true });
    } catch (_) {
        return undefined;
    }
}

async function matchPortalPath(pathname) {
    try {
        const cache = await caches.open(PORTAL_CACHE);
        const request = new Request(new URL(pathname, self.location.origin).href);
        return await cache.match(request, { ignoreVary: true });
    } catch (_) {
        return undefined;
    }
}

async function deletePortalCaches() {
    try {
        const keys = await caches.keys();
        await Promise.all(
            keys.filter((key) => key.startsWith(PORTAL_PREFIX)).map((key) => caches.delete(key))
        );
    } catch (_) {
        // Cache API unavailable: nothing to clear.
    }
}

async function cacheFirst(request) {
    try {
        const cache = await caches.open(SHELL_CACHE);
        const cached = await cache.match(request);
        if (cached) return cached;
    } catch (_) {
        // Fall through to the network if the Cache API is unavailable.
    }

    const response = await fetch(request);
    await putInCache(request, response);
    return response;
}

async function networkFirstNavigation(request) {
    try {
        return await fetch(request);
    } catch (_) {
        // Never serve a cached portal page (which would leak another/expired session) for a
        // sign-in path. Auth paths get the neutral offline page instead.
        try {
            const url = new URL(request.url);
            if (isPortalAuthPath(url.pathname)) {
                return inlineOfflineResponse();
            }
        } catch (_) {
            // Ignore malformed URLs and fall through to the offline page.
        }

        const cached = (await caches.match(OFFLINE_URL, { cacheName: SHELL_CACHE }))
            || (await caches.match(OFFLINE_URL));

        if (cached) return cached;

        return inlineOfflineResponse();
    }
}

async function networkFirstPortalPage(request) {
    try {
        const response = await fetch(request);

        // A portal page that ends on the login screen means the cookie is gone or expired.
        const path = finalPath(response);
        if (path && isPortalAuthPath(path)) {
            await notifySessionExpired();
            return response;
        }

        if (isCacheablePortalPage(response)) {
            await putInPortalCache(request, response);
        }
        return response;
    } catch (_) {
        const exact = await matchPortalCache(request);
        if (exact) {
            if (isFreshPortalResponse(exact)) return exact;
            // Expired copy: remove it so the stale page cannot be served again.
            try {
                const cache = await caches.open(PORTAL_CACHE);
                await cache.delete(request);
            } catch (_) {
                // Best-effort cleanup.
            }
        }

        const home = await matchPortalPath('/portal');
        if (home && isFreshPortalResponse(home)) return home;

        const offline = (await caches.match(OFFLINE_URL, { cacheName: SHELL_CACHE }))
            || (await caches.match(OFFLINE_URL));
        if (offline) return offline;

        return inlineOfflineResponse();
    }
}

async function networkFirstPortalApi(request) {
    try {
        const response = await fetch(request);
        if (response.status === 401 || (finalPath(response) && isPortalAuthPath(finalPath(response)))) {
            await notifySessionExpired();
            return response;
        }
        if (isCacheablePortalApi(response)) {
            await putInPortalCache(request, response);
        }
        return response;
    } catch (_) {
        const cached = await matchPortalCache(request);
        if (cached) return cached;
        return Response.error();
    }
}

async function handlePortalLogout(request) {
    let response;
    try {
        response = await fetch(request);
    } catch (_) {
        // The server could not be reached, so it cannot revoke the session or send Clear-Site-Data.
        // Fail closed: wipe local data and send the user to the sign-in page.
        await Promise.all([deletePortalCaches(), deletePortalIndexedDb()]);
        try {
            const clientList = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
            clientList.forEach((client) => {
                try { client.postMessage({ type: 'PORTAL_LOGGED_OUT' }); } catch (_) { /* ignore */ }
            });
        } catch (_) {
            // matchAll is best-effort.
        }
        try {
            return Response.redirect(
                new URL('/portal/login?offlineLogout=1', self.location.origin).toString(), 303);
        } catch (_) {
            return inlineOfflineResponse();
        }
    }

    // A logout navigation may surface as a same-origin redirect (opaqueredirect).
    const succeeded = response
        && (response.ok || response.type === 'opaqueredirect' || response.status === 0);

    if (succeeded) {
        await Promise.all([deletePortalCaches(), deletePortalIndexedDb()]);
        try {
            const clientList = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
            clientList.forEach((client) => {
                try {
                    client.postMessage({ type: 'PORTAL_LOGGED_OUT' });
                } catch (_) {
                    // A closing client must not break logout.
                }
            });
        } catch (_) {
            // matchAll is best-effort.
        }
    }

    return response;
}

function inlineOfflineResponse() {
    return new Response(
        '<!doctype html><html lang="ar" dir="rtl"><meta charset="utf-8">'
        + '<title>غير متصل</title><body style="font-family:system-ui,sans-serif;'
        + 'text-align:center;padding:48px;color:#08322c">'
        + '<h1 style="font-size:1.25rem">أنت غير متصل بالإنترنت حالياً</h1>'
        + '<p>يرجى التحقق من الاتصال والمحاولة مرة أخرى.</p></body></html>',
        { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8' } }
    );
}

self.addEventListener('fetch', (event) => {
    const request = event.request;

    if (request.method !== 'GET') {
        // Logout is the only write that must still reach the network so the cookie is cleared.
        if (isPortalLogoutRequest(request)) {
            event.respondWith(handlePortalLogout(request));
        }
        return;
    }

    let url;
    try {
        url = new URL(request.url);
    } catch (_) {
        return;
    }

    if (url.protocol !== 'http:' && url.protocol !== 'https:') return;

    // Cross-origin requests are left entirely to the browser.
    if (!isSameOrigin(url)) return;

    if (isNavigationRequest(request)) {
        if (isPortalPage(url)) {
            event.respondWith(networkFirstPortalPage(request));
        } else {
            event.respondWith(networkFirstNavigation(request));
        }
        return;
    }

    if (isPortalApi(url)) {
        event.respondWith(networkFirstPortalApi(request));
        return;
    }

    if (isStaticAsset(url)) {
        event.respondWith(cacheFirst(request));
        return;
    }

    // Dynamic same-origin traffic (API JSON, form posts, downloads): network-only.
    event.respondWith(fetch(request).catch(() => Response.error()));
});
